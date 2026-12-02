// Packs a folder into a .tar.gz with Unix permissions (executables 755, files 644), also when built on Windows.
// Usage: dotnet run --file installer/pack-tar.cs -- <folder> <out.tar.gz> <executable name> [<executable name> …]
// The archive contains the folder's contents (not the folder itself); paths use '/'.
#:property PublishAot=false
using System.Formats.Tar;
using System.IO.Compression;

if (args.Length < 3) { Console.Error.WriteLine("usage: pack-tar <folder> <out.tar.gz> <exe> [exe …]"); return 1; }
string src = Path.GetFullPath(args[0]), dst = Path.GetFullPath(args[1]);
var exes = new HashSet<string>(args.Skip(2));
const UnixFileMode Exec = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
const UnixFileMode Plain = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

await using (var fs = File.Create(dst))
await using (var gz = new GZipStream(fs, CompressionLevel.SmallestSize))
await using (var tar = new TarWriter(gz, TarEntryFormat.Pax))
{
    var now = DateTimeOffset.UtcNow;
    foreach (var dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories).OrderBy(d => d, StringComparer.Ordinal))
    {
        string rel = Path.GetRelativePath(src, dir).Replace('\\', '/') + "/";
        await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, rel) { Mode = Exec, ModificationTime = now });
    }
    foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
    {
        string rel = Path.GetRelativePath(src, file).Replace('\\', '/');
        await using var data = File.OpenRead(file);
        await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, rel) { Mode = exes.Contains(Path.GetFileName(file)) ? Exec : Plain, ModificationTime = now, DataStream = data });
    }
}
Console.WriteLine($"{Path.GetFileName(dst)}: {new FileInfo(dst).Length / 1048576.0:0.0} MB");
return 0;
