using System.Globalization;
using System.IO;
using System.Text.Json;
using PressPlay.Common;
using PressPlay.Models;

namespace PressPlay.Serialization;

/// <summary>A copy of a project that was never saved because the program or the computer stopped.</summary>
public sealed record RecoverableProject(string ProjectId, string Name, string? OriginalPath, DateTime SavedAt, string File);

public sealed record ProjectVersion(DateTime SavedAt, string File, long Size);

/// <summary>
/// Two safety nets: a recovery copy of whatever hasn't been saved, thrown away once it has, and the last
/// versions of every saved project. Projects take a few kilobytes, so keeping them costs nothing.
/// </summary>
public sealed class AutosaveStore(string folder)
{
    private sealed record Ticket(string Name, string? OriginalPath, DateTime SavedAt, int ProcessId);

    private string RecoveryFile(string id) => Path.Combine(folder, id + ProjectSerializer.Extension);
    private string TicketFile(string id) => Path.Combine(folder, id + ".json");
    private string VersionFolder(string id) => Path.Combine(folder, "Versions", id);

    /// <summary>Writes the recovery copy. The bytes are prepared by the caller, so this can run on any thread.</summary>
    public void WriteRecovery(string id, string name, string? originalPath, byte[] data)
    {
        Directory.CreateDirectory(folder);
        ProjectSerializer.WriteAtomically(RecoveryFile(id), data);
        ProjectSerializer.WriteAtomically(TicketFile(id), JsonSerializer.SerializeToUtf8Bytes(new Ticket(name, originalPath, DateTime.Now, Environment.ProcessId)));
    }

    /// <summary>The work is safe or was discarded on purpose.</summary>
    public void ClearRecovery(string id)
    {
        TryDelete(TicketFile(id));
        TryDelete(RecoveryFile(id));
    }

    /// <summary>Work left behind by a session that ended badly. Projects open in another window aren't included.</summary>
    public List<RecoverableProject> FindRecoverable()
    {
        var result = new List<RecoverableProject>();
        if (!Directory.Exists(folder))
            return result;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (JsonSerializer.Deserialize<Ticket>(File.ReadAllBytes(file)) is not { } ticket || !File.Exists(RecoveryFile(id)) || IsRunning(ticket.ProcessId))
                    continue;
                result.Add(new RecoverableProject(id, ticket.Name, ticket.OriginalPath, ticket.SavedAt, RecoveryFile(id)));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Recovery file {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        return result.OrderByDescending(r => r.SavedAt).ToList();
    }

    private static bool IsRunning(int processId)
    {
        if (processId == Environment.ProcessId)
            return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            return process.ProcessName == self.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    // ── Versions ────────────────────────────────────────────────────────────

    /// <summary>Keeps a copy of a project that has just been saved.</summary>
    public void AddVersion(string id, byte[] data, int keep)
    {
        if (keep <= 0)
            return;
        var versions = VersionFolder(id);
        Directory.CreateDirectory(versions);
        var name = Path.Combine(versions, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ProjectSerializer.Extension);
        ProjectSerializer.WriteAtomically(name, data);
        foreach (var old in Versions(id).Skip(keep))
            TryDelete(old.File);
    }

    /// <summary>Newest first.</summary>
    public List<ProjectVersion> Versions(string id)
    {
        var versions = VersionFolder(id);
        if (!Directory.Exists(versions))
            return new();
        return new DirectoryInfo(versions).GetFiles("*" + ProjectSerializer.Extension)
            .Select(f => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f.Name), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                ? new ProjectVersion(time, f.FullName, f.Length)
                : null)
            .OfType<ProjectVersion>().OrderByDescending(v => v.SavedAt).ToList();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not delete {Path.GetFileName(path)}: {ex.Message}");
        }
    }
}
