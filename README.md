# FiveM audiobuild

A .NET 8 command-line tool for building GTA V audio banks and sound definitions for FiveM. Compile mono WAV files into an AWC, convert Dat54 and Dat151 XML to REL, then read the output back to verify it. Each command returns an exit code so it can run as part of a resource build.

## Build on Windows

Install Git and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Run these commands in PowerShell from a directory where you want both checkouts. The dependency is pinned to the revision tested here.

```powershell
git clone https://github.com/cuppacodes/fivem-audiobuild.git
git clone https://github.com/dexyfex/CodeWalker.git
git -C CodeWalker checkout --detach 485d56bec00262ed7fa472261cce7bbc6202b96e
Set-Location fivem-audiobuild
dotnet build -c Release
$tool = Join-Path $PWD 'bin/Release/net8.0/audiobuild.exe'
& $tool --help
```

With an existing checkout, pass its root to MSBuild. The directory must contain `CodeWalker.Core/CodeWalker.Core.csproj`.

```powershell
dotnet build -c Release "-p:CodeWalkerDir=D:/src/CodeWalker"
```

## Run the examples

The examples use standard Python 3.9+ and work without GTA V or a FiveM server. Run them from the repository root after building.

```powershell
python examples/selftest.py
```

The test creates a one-second diagnostic tone in a temporary directory, packs and extracts it, and compares all 44,100 PCM samples. It checks the Dat54 sound set, its stream in the compiled bank and the Dat151 record type. It also checks that a second sound pointing to a missing stream fails, along with missing or stereo WAVs, malformed stream definitions, incorrect file names and mismatched sample counts. Look for the final `PASS` line.

### Build a bank and a sound set

To keep the output for inspection, run these steps in the same shell as the build.

```powershell
python examples/selftest.py --tone
& $tool awc examples/bank.xml out out/abtest.awc
& $tool rel examples/sounds.xml out/abtest_sounds.dat54.rel
& $tool checkstreams out/abtest_sounds.dat54.rel out/abtest.awc
& $tool readawc out/abtest.awc out/readback
& $tool readrel out/abtest_sounds.dat54.rel out/readback/sounds.xml
```

[bank.xml](examples/bank.xml) declares a stream named `ab_test_tone`. Its `FileName` selects `tone.wav` from the directory passed to `awc`. In [sounds.xml](examples/sounds.xml), the `SimpleSound` uses that stream name without a file extension. The sound set connects the event `beep` to that sound. On readback, CodeWalker may represent names with hashes.

For your own short effects, start with a standard mono, 16-bit PCM WAV. The example uses 44.1 kHz. Set `SampleRate` and `Samples` to the input rate and frame count. The reader expects a 16-byte `fmt ` chunk followed immediately by `data`. Use a plain file name in the XML and supply its directory on the command line. Export a plain WAV with no intervening metadata chunks if the tool rejects your header.

### Verify a game configuration

[game.xml](examples/game.xml) is an empty emitter list for checking the Dat151 format. It is independent of the tone example.

```powershell
& $tool rel examples/game.xml out/abtest_game.dat151.rel
& $tool readrel out/abtest_game.dat151.rel out/readback/game.xml
```

For a FiveM resource, the wave pack directory and container name must agree. For instance, the bank above belongs at `sfx/dlc_abtest/abtest.awc`. When declaring a configuration in a manifest, list the full file in `files` and use the stem ending in `.dat` in the corresponding `data_file` line.

```lua
files {
    'audio/abtest_sounds.dat54.rel',
    'sfx/dlc_abtest/abtest.awc'
}
data_file 'AUDIO_SOUNDDATA' 'audio/abtest_sounds.dat'
data_file 'AUDIO_WAVEPACK' 'sfx/dlc_abtest'
```

The snippet illustrates mounting. For a one-shot stream, use `<LoopPoint value="-1"/>` as in the example. A value of zero can cause the sound to repeat from the first frame. The self-test checks that this setting survives the round trip. Check actual event playback in your game build.

On the client, request the mounted bank before playing its first event. This example waits up to five seconds, plays the test tone once when requested and releases the bank when the resource stops.

```lua
local bank = [[DLC_ABTEST\abtest]]
local loaded, pending = false, false

RegisterCommand('abtone', function()
    if pending then return end
    pending = true
    CreateThread(function()
        local start = GetGameTimer()
        while not loaded and GetGameTimer() - start < 5000 do
            local ready = RequestScriptAudioBank(bank, false)
            loaded = ready == true or ready == 1
            if not loaded then Wait(50) end
        end
        pending = false
        if loaded then
            PlaySoundFrontend(-1, 'beep', 'ab_test_set', false)
        else
            print('Test bank unavailable')
        end
    end)
end, false)

AddEventHandler('onClientResourceStop', function(resource)
    if resource == GetCurrentResourceName() and loaded then
        ReleaseNamedScriptAudioBank(bank)
    end
end)
```

## Commands

| Command | Arguments | Output |
| --- | --- | --- |
| `awc` | `bank.xml wav-directory bank.awc` | Wave container |
| `readawc` | `bank.awc directory` | Bank XML and extracted streams |
| `rel` | `input.xml output.rel` | Binary audio definitions |
| `readrel` | `input.rel output.xml` | Readable audio definitions |
| `checkstreams` | `sounds.dat54.rel bank.awc` | Check every SimpleSound stream ID against one compiled bank |
| `dumprel` | `archive-path-suffix output.xml` | First local game REL matching the suffix |

Run `checkstreams` after building both files. It expects at least one SimpleSound and a single container. The AWC stores only the low 29 bits of each stream name hash. The check compares those bits directly, even when the XML readback uses different names. It cannot distinguish hash collisions, verify the mounted path or confirm in-game playback. The standalone `rel` command still works without a bank.

Use trusted inputs and a fresh output directory. Commands may overwrite existing outputs. Exit codes are `0` for success, `1` for a processing error and `2` for incorrect arguments.

### Optional local inspection

Only `dumprel` requires a compatible game installation. Set `GTA5_DIR` to its root. Set `GTA5_GEN9=1` for Enhanced. Leave it unset for Legacy. Supply enough of the archive path to distinguish the desired version of the file.

```powershell
$env:GTA5_DIR = 'D:/Games/Grand Theft Auto V'
& $tool dumprel 'update.rpf/x64/audio/config/game.dat151.rel' out/local-game.xml
```

Keep local game extracts private. No game files or keys are included in this repository.

## Credits and licence

Derived from the [audiobuild tool in Skiver Runt](https://github.com/cuppacodes/skiver-runt/tree/53484fba99f5cce9e5e44de4b8ef5772c630fa4f/tools/audiobuild). The wrapper and examples are published under [GPLv3](LICENSE). [CodeWalker](https://github.com/dexyfex/CodeWalker) by dexyfex provides the file format support. The tested CodeWalker revision has no top-level licence file. Obtain that dependency separately and confirm permission before redistributing its code or binaries.
