// SPDX-License-Identifier: GPL-3.0-only
using CodeWalker.GameFiles;
using System.Xml.Linq;

const string help = """
    FiveM audiobuild
    Usage
      audiobuild awc     <bank.xml> <wav-directory> <bank.awc>
      audiobuild rel     <config.xml> <config.rel>
      audiobuild readawc <bank.awc> <output-directory>
      audiobuild readrel <config.rel> <config.xml>
      audiobuild checkstreams <sounds.dat54.rel> <bank.awc>
      audiobuild dumprel <archive-path-suffix> <config.xml>
    Only dumprel needs GTA5_DIR. Set GTA5_GEN9=1 for Enhanced.
    """;

if (args is ["-h" or "--help" or "help"])
{
    Console.WriteLine(help);
    return 0;
}

try
{
    switch (args)
    {
        case ["awc", var xml, var wavDir, var output]:
            BuildBank(xml, wavDir, output);
            break;
        case ["rel", var xml, var output]:
            var rel = XmlRel.GetRel(File.ReadAllText(xml));
            if (rel?.RelDatas is not { Length: > 0 })
                throw new InvalidDataException("Config contains no audio records.");
            Save(output, rel.Save());
            Console.WriteLine($"{output} ({rel.RelDatas.Length} records)");
            break;
        case ["readawc", var input, var directory]:
            var awc = ReadBank(input);
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, Path.GetFileName(input) + ".xml");
            File.WriteAllText(file, AwcXml.GetXml(awc, directory));
            Console.WriteLine($"{file} ({awc.Streams.Length} streams)");
            break;
        case ["readrel", var input, var output]:
            WriteConfig(ReadConfig(input), output);
            break;
        case ["checkstreams", var sounds, var bank]:
            CheckStreams(ReadConfig(sounds), ReadBank(bank));
            break;
        case ["dumprel", var suffix, var output]:
            WriteConfig(FindConfig(suffix), output);
            break;
        default:
            Console.Error.WriteLine(help);
            return 2;
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"audiobuild: {ex.Message}");
    return 1;
}

static void Save(string output, byte[] bytes)
{
    if (bytes is not { Length: > 0 }) throw new InvalidDataException("No data to write.");
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
    File.WriteAllBytes(output, bytes);
}

static void BuildBank(string xmlPath, string wavDir, string output)
{
    var xml = File.ReadAllText(xmlPath);
    var root = XDocument.Parse(xml).Root;
    if (root?.Name != "AudioWaveContainer")
        throw new InvalidDataException("Expected AudioWaveContainer XML.");
    var streams = root.Element("Streams")?.Elements("Item").ToList();
    if (streams is not { Count: > 0 }) throw new InvalidDataException("No streams in bank XML.");
    // CodeWalker can silently skip a missing file. Fail before writing an empty bank.
    var multichannel = string.Equals((string)root.Element("MultiChannel")?.Attribute("value"), "true", StringComparison.OrdinalIgnoreCase);
    foreach (var stream in streams)
    {
        var name = stream.Element("FileName")?.Value;
        var audio = stream.Descendants("Codec").Any(x => x.Value is "PCM" or "ADPCM");
        var wave = name?.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) == true;
        if (audio && !wave)
            throw new InvalidDataException("A PCM or ADPCM stream needs a .wav FileName.");
        if (string.IsNullOrWhiteSpace(name))
            continue; // container metadata stream
        if (name.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new InvalidDataException("Use a plain file name. Pass the directory separately.");
        if (wave && !multichannel && (!audio || !stream.Descendants("Type").Any(x => x.Value == "data")))
            throw new InvalidDataException($"Missing data or format chunk for {name}.");
        var path = Path.Combine(wavDir, name);
        if (!File.Exists(path)) throw new FileNotFoundException($"Missing wave input: {path}");
        if (wave) CheckWave(path, stream);
    }
    var bank = XmlAwc.AwcYft(xml, wavDir);
    if (bank?.Streams?.Length != streams.Count)
        throw new InvalidDataException("Bank stream count differs from the XML.");
    foreach (var stream in bank.Streams)
        if ((stream.DataChunk != null || (!multichannel && stream.FormatChunk != null)) &&
            stream.DataChunk?.Data is not { Length: > 0 })
            throw new InvalidDataException("Empty audio data. Check the source WAV format and file name.");
    Save(output, bank.Save());
    Console.WriteLine($"{output} ({bank.Streams.Length} streams)");
}

static void CheckWave(string path, XElement stream)
{
    // CodeWalker expects the audio data immediately after the fmt chunk.
    using var reader = new BinaryReader(File.OpenRead(path));
    string Chunk() => System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4));
    if (Chunk() != "RIFF" || reader.ReadUInt32() + 8L > reader.BaseStream.Length ||
        Chunk() != "WAVE" || Chunk() != "fmt " || reader.ReadUInt32() != 16 ||
        reader.ReadUInt16() != 1 || reader.ReadUInt16() != 1)
        throw new InvalidDataException($"Expected a standard mono PCM WAV: {path}");
    var rate = reader.ReadUInt32();
    if (rate is 0 or > 65535 || reader.ReadUInt32() != rate * 2 ||
        reader.ReadUInt16() != 2 || reader.ReadUInt16() != 16 || Chunk() != "data")
        throw new InvalidDataException($"Expected mono PCM16 with fmt followed by data: {path}");
    var size = reader.ReadUInt32();
    if (size == 0 || size % 2 != 0 || size > reader.BaseStream.Length - reader.BaseStream.Position)
        throw new InvalidDataException($"Empty or truncated wave data: {path}");
    var format = stream.Element("Chunks")?.Elements("Item").FirstOrDefault(x => x.Element("Type")?.Value == "format");
    if (format?.Element("Codec")?.Value == "PCM" &&
        ((uint?)format.Element("Samples")?.Attribute("value") != size / 2 ||
         (uint?)format.Element("SampleRate")?.Attribute("value") != rate))
        throw new InvalidDataException($"Set Samples to {size / 2} and SampleRate to {rate} in the XML for {path}.");
}

static AwcFile ReadBank(string input)
{
    var awc = new AwcFile();
    var data = File.ReadAllBytes(input);
    awc.Load(data, new RpfResourceFileEntry { Name = Path.GetFileName(input), FileSize = (uint)data.Length });
    if (!string.IsNullOrEmpty(awc.ErrorMessage) || awc.Streams is not { Length: > 0 })
        throw new InvalidDataException(awc.ErrorMessage ?? "Bank contains no streams.");
    return awc;
}

static RelFile ReadConfig(string input)
{
    var bytes = File.ReadAllBytes(input);
    var rel = new RelFile();
    rel.Load(bytes, new RpfBinaryFileEntry { Name = Path.GetFileName(input), FileSize = (uint)bytes.Length });
    return rel;
}

static void CheckStreams(RelFile rel, AwcFile bank)
{
    var sounds = rel.RelDatas?.OfType<Dat54SimpleSound>().ToArray();
    if (sounds is not { Length: > 0 })
        throw new InvalidDataException("Expected a Dat54 REL with at least one SimpleSound.");
    if (sounds.Any(s => s.ContainerName.Hash != sounds[0].ContainerName.Hash))
        throw new InvalidDataException("checkstreams expects SimpleSounds from a single bank.");

    // AWC stores the chunk count in the upper three bits of each stream entry.
    var ids = bank.Streams.Select(s => s.StreamInfo.Id).ToHashSet();
    foreach (var sound in sounds)
    {
        var id = sound.FileName.Hash & 0x1FFFFFFF;
        if (sound.FileName.Hash == 0 || !ids.Contains(id))
            throw new InvalidDataException(
                $"SimpleSound 0x{sound.NameHash.Hex} references missing stream 0x{id:X8} (FileName 0x{sound.FileName.Hex}).");
    }
    Console.WriteLine($"Matched {sounds.Length} SimpleSound reference(s) in {bank.Name}.");
}

static void WriteConfig(RelFile rel, string output)
{
    if (rel?.RelDatas is not { Length: > 0 }) throw new InvalidDataException("No audio records in REL.");
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
    File.WriteAllText(output, RelXml.GetXml(rel));
    Console.WriteLine($"{output} ({rel.RelDatas.Length} records)");
}

static RelFile FindConfig(string suffix)
{
    var gta = Environment.GetEnvironmentVariable("GTA5_DIR");
    if (string.IsNullOrWhiteSpace(gta) || !Directory.Exists(gta))
        throw new DirectoryNotFoundException("Set GTA5_DIR to the local game installation for dumprel.");
    suffix = suffix.Replace('/', '\\');
    if (!suffix.EndsWith(".rel", StringComparison.OrdinalIgnoreCase))
        throw new ArgumentException("Supply an archive path ending in .rel.");
    var enhanced = Environment.GetEnvironmentVariable("GTA5_GEN9") == "1";
    GTA5Keys.LoadFromPath(gta, enhanced, null);
    var manager = new RpfManager();
    manager.Init(gta, enhanced, _ => { }, Console.Error.WriteLine, false, true);
    foreach (var archive in manager.AllRpfs)
        foreach (var entry in archive.AllEntries ?? [])
            if (entry.Path.Replace('/', '\\').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return manager.GetFile<RelFile>(entry);
    throw new FileNotFoundException($"No REL matching {suffix}.");
}
