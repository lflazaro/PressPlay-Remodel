using System.Globalization;
using PressPlay.Models;

namespace PressPlay.Audio;

/// <summary>How the sound of a file is processed before it is mixed.</summary>
public readonly record struct AudioVariant(double Speed, bool Clean, bool Disguise)
{
    public static AudioVariant Of(MediaTrackItem item) => new(item.Speed, item.CleanVoice, item.DisguiseVoice);

    /// <summary>The file as recorded.</summary>
    public bool IsPlain => Speed == 1 && !Clean && !Disguise;

    public string Key => IsPlain ? "" : string.Create(CultureInfo.InvariantCulture, $"s{Speed:0.####}{(Clean ? "c1" : "")}{(Disguise ? "d2" : "")}");

    public string Filters
    {
        get
        {
            var filters = new List<string>();
            if (Clean)
            {
                // Rumble, handling noise and wind sit below 90 Hz; the rest is steady noise the denoiser learns by itself.
                filters.Add("highpass=f=90:p=2");
                filters.Add("afftdn=nr=14:nf=-38:tn=1");
            }

            if (Disguise)
            {
                // Taking the phase away flattens the melody of the voice, which can't be recovered afterwards.
                // Shifting the pitch alone, as is often done, can be undone by anybody with an audio editor.
                filters.Add("afftfilt=real='hypot(re,im)':imag='0':win_size=1024:overlap=0.75");
                filters.Add("asetrate=48000*0.84,aresample=48000,atempo=1/0.84".Replace("1/0.84", (1 / 0.84).ToString("0.######", CultureInfo.InvariantCulture)).Replace("48000*0.84", "40320"));
                filters.Add("highpass=f=120,lowpass=f=5200,volume=1.6");
            }

            if (Speed != 1 && Speed > 0)
            {
                double rest = Speed;
                while (rest < 0.5)
                {
                    filters.Add("atempo=0.5");
                    rest /= 0.5;
                }
                filters.Add(string.Create(CultureInfo.InvariantCulture, $"atempo={rest:0.######}"));
            }
            return string.Join(",", filters);
        }
    }
}
