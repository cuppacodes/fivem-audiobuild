"""Generate a test signal and round-trip both file types. No game installation needed."""
import copy
import math
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import wave
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
DLL = HERE.parent / "bin/Release/net8.0/audiobuild.dll"


def run(*args, expect=0, error=None):
    result = subprocess.run(["dotnet", str(DLL), *map(str, args)], capture_output=True, text=True)
    if result.returncode != expect:
        raise RuntimeError(f"{args[0]} returned {result.returncode}: {result.stderr or result.stdout}")
    if error and error not in result.stderr:
        raise RuntimeError(f"Expected '{error}' from {args[0]}, got {result.stderr}")
    print((result.stdout or result.stderr).strip())


def tone(path, channels=1):
    rate = 44100
    pcm = bytearray()
    for i in range(rate):
        fade = min(1.0, i / 441, (rate - i - 1) / 441)
        sample = round(5000 * fade * math.sin(2 * math.pi * 440 * i / rate))
        pcm.extend(struct.pack("<h", sample) * channels)
    with wave.open(str(path), "wb") as target:
        target.setparams((channels, 2, rate, 0, "NONE", "not compressed"))
        target.writeframes(pcm)
    return pcm


def check(out):
    wav = out / "tone.wav"
    bank = out / "abtest.awc"
    extracted = out / "readback"
    run("awc", HERE / "bank.xml", out, bank, expect=1)
    tone(wav, 2)
    run("awc", HERE / "bank.xml", out, bank, expect=1)
    pcm = tone(wav)
    template = (HERE / "bank.xml").read_text(encoding="utf-8")
    invalid = out / "invalid.xml"
    for old, new in (("<Item><Type>data</Type></Item>", ""), ("tone.wav", "sub/tone.wav"),
                     ("tone.wav", "tone.bin"), ('Samples value="44100"', 'Samples value="44099"')):
        invalid.write_text(template.replace(old, new), encoding="utf-8")
        run("awc", invalid, out, bank, expect=1)
    if bank.exists():
        raise RuntimeError("Bad input produced a bank")
    run("awc", HERE / "bank.xml", out, bank)
    run("readawc", bank, extracted)
    bank_xml = ET.parse(extracted / "abtest.awc.xml")
    if bank_xml.find(".//LoopPoint").get("value") != "-1":
        raise RuntimeError("The test tone must be a one-shot")
    [generated] = extracted.glob("*.wav")
    with wave.open(str(generated), "rb") as source:
        if source.getparams()[:4] != (1, 2, 44100, 44100) or source.readframes(44100) != pcm:
            raise RuntimeError("PCM changed on round trip")
    for kind, number in (("sounds", 54), ("game", 151)):
        cfg = out / f"abtest_{kind}.dat{number}.rel"
        original = HERE / f"{kind}.xml"
        readback = extracted / f"{kind}.xml"
        run("rel", original, cfg)
        run("readrel", cfg, readback)
        actual = ET.parse(readback).getroot()
        expected = ET.parse(original).getroot()
        types = lambda node: sorted(x.get("type") for x in node.findall("Items/Item"))
        if actual.tag != expected.tag or types(actual) != types(expected):
            raise RuntimeError(f"Incorrect record types in {readback}")
        if number == 54:
            run("checkstreams", cfg, bank)
            event = actual.find("Items/Item[@type='SoundSet']/SoundSets/Item")
            sound = actual.find("Items/Item[@type='SimpleSound']")
            if event.findtext("ChildSound") != sound.findtext("Name") or not sound.findtext("FileName"):
                raise RuntimeError("SoundSet reference lost")
            # Keep the valid sound and add a second one whose stream is absent.
            bad = copy.deepcopy(expected.find("Items/Item[@type='SimpleSound']"))
            bad.find("Name").text = "ab_broken_sound"
            bad.find("FileName").text = "missing_stream"
            expected.find("Items").append(bad)
            ET.ElementTree(expected).write(invalid, encoding="utf-8")
            broken = out / "invalid.dat54.rel"
            run("rel", invalid, broken)
            run("checkstreams", broken, bank, expect=1, error="missing stream")
    print("PASS: exact PCM, Dat54 stream references, Dat151 and negative tests")


if __name__ == "__main__":
    if len(sys.argv) == 2 and sys.argv[1] == "--tone":
        out = HERE.parent / "out"
        out.mkdir(exist_ok=True)
        tone(out / "tone.wav")
        print("Wrote out/tone.wav")
    elif len(sys.argv) == 1:
        with tempfile.TemporaryDirectory(prefix="audio test ") as directory:
            check(Path(directory))
    else:
        sys.exit("Usage: python examples/selftest.py [--tone]")
