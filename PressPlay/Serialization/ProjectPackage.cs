using System.IO;
using System.IO.Compression;
using PressPlay.Export;
using PressPlay.Models;

namespace PressPlay.Serialization;

public sealed record PackageOptions
{
    /// <summary>Folder that will hold the package.</summary>
    public required string Folder { get; init; }
    public required string Name { get; init; }

    /// <summary>Leave out the files that aren't on the timeline.</summary>
    public bool OnlyUsed { get; init; } = true;

    /// <summary>Add the rundown in PDF and Excel.</summary>
    public bool WithRundown { get; init; } = true;

    /// <summary>One file instead of a folder.</summary>
    public bool IsZip { get; init; }
}

/// <param name="Path">The folder or the zip file.</param>
/// <param name="Missing">Files of the story that couldn't be found.</param>
public sealed record PackageResult(string Path, int Files, long Bytes, IReadOnlyList<string> Missing);

/// <summary>
/// Puts a story and everything it needs in one place: to hand it over, to go on at another computer or to keep
/// it. The originals aren't touched.
/// </summary>
public static class ProjectPackage
{
    /// <summary>Everything the story is made of: files, logos and pictures inside graphics.</summary>
    public static List<string> FilesOf(Project project, bool onlyUsed)
    {
        var used = project.AllItems.OfType<MediaTrackItem>().Select(i => i.ClipId).ToHashSet();
        return project.Clips.Where(c => !onlyUsed || used.Contains(c.Id)).Select(c => c.FilePath)
            .Concat(project.AllItems.OfType<GraphicTrackItem>().SelectMany(g => g.ImagePaths)).Append(project.Brand.LogoPath)
            .Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static long SizeOf(IEnumerable<string> files) => files.Select(f => new FileInfo(f)).Where(f => f.Exists).Sum(f => f.Length);

    public static async Task<PackageResult> WriteAsync(Project project, IReadOnlyDictionary<string, byte[]> posters, PackageOptions options, IProgress<(double Fraction, string File)>? progress = null, CancellationToken cancel = default)
    {
        // A copy, so the project can go on being edited meanwhile.
        var copy = ProjectJson.Clone(project);
        copy.Id = new Project().Id;
        var files = FilesOf(copy, options.OnlyUsed);
        var found = files.Where(File.Exists).ToList();
        if (options.OnlyUsed)
        {
            var used = copy.AllItems.OfType<MediaTrackItem>().Select(i => i.ClipId).ToHashSet();
            foreach (var clip in copy.Clips.Where(c => !used.Contains(c.Id)).ToList())
                copy.Clips.Remove(clip);
        }

        // Two cameras can have a file with the same name.
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            string stem = Path.GetFileNameWithoutExtension(file), extension = Path.GetExtension(file), name = stem + extension;
            for (int n = 2; !taken.Add(name); n++)
                name = $"{stem} {n}{extension}";
            names[file] = Path.Combine("Media", name);
        }
        foreach (var clip in copy.Clips.Where(c => names.ContainsKey(c.FilePath)))
            clip.FilePath = clip.RelativePath = names[clip.FilePath];
        foreach (var graphic in copy.AllItems.OfType<GraphicTrackItem>())
            graphic.MoveImages(path => names.GetValueOrDefault(path, path));
        if (names.TryGetValue(copy.Brand.LogoPath, out var logo))
            copy.Brand.LogoPath = logo;

        Directory.CreateDirectory(options.Folder);
        var target = Path.Combine(options.Folder, options.Name + (options.IsZip ? ".zip" : ""));
        for (int n = 2; File.Exists(target) || Directory.Exists(target); n++)
            target = Path.Combine(options.Folder, $"{options.Name} {n}{(options.IsZip ? ".zip" : "")}");
        var partial = target + ".part";
        long total = Math.Max(1, SizeOf(found)), done = 0;
        try
        {
            await Task.Run(async () =>
            {
                using var zip = options.IsZip ? ZipFile.Open(partial, ZipArchiveMode.Create) : null;
                async Task WriteAsync(string relative, Func<Stream, Task> write, bool isCompressible)
                {
                    if (zip is not null)
                    {
                        await using var entry = zip.CreateEntry($"{options.Name}/{relative.Replace('\\', '/')}", isCompressible ? CompressionLevel.Optimal : CompressionLevel.NoCompression).Open();
                        await write(entry);
                        return;
                    }
                    var path = Path.Combine(partial, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous);
                    await write(file);
                }

                foreach (var file in found)
                {
                    await WriteAsync(names[file], async output =>
                    {
                        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        var buffer = new byte[1 << 20];
                        for (int read; (read = await input.ReadAsync(buffer, cancel)) > 0;)
                        {
                            await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                            done += read;
                            progress?.Report((Math.Min(0.99, (double)done / total), Path.GetFileName(file)));
                        }
                    }, isCompressible: false);
                    // The date a file was recorded matters.
                    if (zip is null) File.SetLastWriteTimeUtc(Path.Combine(partial, names[file]), File.GetLastWriteTimeUtc(file));
                }

                await WriteAsync(options.Name + ProjectSerializer.Extension, s => s.WriteAsync(ProjectSerializer.Serialize(copy, posters.Where(p => copy.Clips.Any(c => c.Id == p.Key)).ToDictionary(p => p.Key, p => p.Value))).AsTask(), isCompressible: false);
                if (options.WithRundown)
                    foreach (var (extension, write) in new (string, Action<Project, string>)[] { (".pdf", (p, f) => OutlineExport.ToPdf(p, f)), (".xlsx", (p, f) => OutlineExport.ToExcel(p, f)) })
                    {
                        var temporary = Path.Combine(Path.GetTempPath(), $"PressPlay-{Guid.NewGuid():N}{extension}");
                        try
                        {
                            write(copy, temporary);
                            var bytes = await File.ReadAllBytesAsync(temporary, cancel);
                            await WriteAsync("Outline" + extension, s => s.WriteAsync(bytes, cancel).AsTask(), isCompressible: false);
                        }
                        finally
                        {
                            File.Delete(temporary);
                        }
                    }
            }, cancel);
            if (options.IsZip) File.Move(partial, target);
            else Directory.Move(partial, target);
        }
        catch
        {
            // Nothing half done is left behind.
            if (File.Exists(partial)) File.Delete(partial);
            else if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
            throw;
        }
        progress?.Report((1, ""));
        return new PackageResult(target, found.Count, done, files.Except(found).Select(f => Path.GetFileName(f)).ToList());
    }
}
