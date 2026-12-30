using System.IO;
using System.Runtime.CompilerServices;
using PressPlay.Playback;

namespace PressPlay.Tests;

/// <summary>Before any test: no sound, and nothing read from or written to the profile of whoever runs them.</summary>
internal static class TestSetup
{
    private static readonly string Data = Path.Combine(Path.GetTempPath(), "PressPlay.Tests.Data", Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Start()
    {
        Environment.SetEnvironmentVariable("PRESSPLAY_DATA", Data);
        AudioOutput.IsMuted = true;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Delete(Data);
    }

    public static void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Something still has a file open. It is in the temporary folder anyway.
        }
    }
}

/// <summary>A folder for one test, deleted when it ends.</summary>
internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("PressPlay.Tests.").FullName;

    public string this[string name] => System.IO.Path.Combine(Path, name.Replace('/', '\\'));

    public void Dispose() => TestSetup.Delete(Path);
}

/// <summary>Opens the real sound card, playing silence. Only when asked for: PRESSPLAY_SOUND_CARD=1.</summary>
public sealed class SoundCardFactAttribute : FactAttribute
{
    public SoundCardFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PRESSPLAY_SOUND_CARD") != "1")
            Skip = "Opens the sound card; set PRESSPLAY_SOUND_CARD=1 to run it.";
    }
}
