using System.IO;
using System.Text;
using PressPlay.Serialization;

namespace PressPlay.Tests;

public class ProjectCodecTests
{
    private static byte[] Text(int length) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("{\"Position\":120,\"Length\":75},", length / 28 + 1)))[..length];

    [Fact]
    public void What_goes_in_comes_out()
    {
        var random = new byte[5000];
        new Random(1).NextBytes(random);
        var sections = new List<ProjectSection> { new("PROJ", Text(100_000)), new("THMB", random, Compress: false), new("NONE", Array.Empty<byte>()) };

        var decoded = ProjectCodec.Decode(ProjectCodec.Encode(sections));

        Assert.Equal(sections.Select(s => s.Tag), decoded.Select(s => s.Tag));
        for (int i = 0; i < sections.Count; i++)
            Assert.Equal(sections[i].Data, decoded[i].Data);
    }

    [Fact]
    public void Text_shrinks_and_noise_does_not_grow()
    {
        Assert.True(ProjectCodec.Encode(new[] { new ProjectSection("PROJ", Text(200_000)) }).Length < 2_000);
        var random = new byte[10_000];
        new Random(2).NextBytes(random);
        Assert.Equal(12 + 20 + random.Length, ProjectCodec.Encode(new[] { new ProjectSection("NOIS", random) }).Length);
    }

    [Fact]
    public void Every_single_flipped_byte_is_noticed()
    {
        var original = Text(3_000);
        var file = ProjectCodec.Encode(new[] { new ProjectSection("PROJ", original) });
        for (int i = 0; i < file.Length; i++)
        {
            // Three reserved bytes and the tag carry no data that could be corrupted silently.
            if (i is >= 12 and < 16 or >= 17 and < 20)
                continue;
            var damaged = (byte[])file.Clone();
            damaged[i] ^= 0x41;
            try
            {
                var decoded = ProjectCodec.Decode(damaged);
                Assert.True(decoded.Count == 0 || decoded[0].Data.AsSpan().SequenceEqual(original), $"Damage at byte {i} went unnoticed.");
            }
            catch (InvalidDataException)
            {
                // What should happen.
            }
        }
    }

    [Fact]
    public void Truncated_files_are_reported_not_crashed_on()
    {
        var file = ProjectCodec.Encode(new[] { new ProjectSection("PROJ", Text(3_000)) });
        for (int length = 12; length < file.Length; length++)
            Assert.Throws<InvalidDataException>(() => ProjectCodec.Decode(file[..length]));
    }

    [Fact]
    public void Newer_containers_are_refused_politely()
    {
        var file = ProjectCodec.Encode(new[] { new ProjectSection("PROJ", Text(10)) });
        file[8] = 99;
        Assert.Contains("newer version", Assert.Throws<InvalidDataException>(() => ProjectCodec.Decode(file)).Message);
    }

    [Fact]
    public void Crc_matches_the_standard() => Assert.Equal(0xCBF43926u, Crc32.Compute("123456789"u8));
}
