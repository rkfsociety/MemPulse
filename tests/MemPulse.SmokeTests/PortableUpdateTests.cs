using System.IO.Compression;
using MemPulse.Core;
using Xunit;

namespace MemPulse.SmokeTests;

public sealed class PortableUpdateTests
{
    [Theory]
    [InlineData("../MemPulse.exe")]
    [InlineData("extra.dll")]
    [InlineData("MemPulse.exe")]
    public void Extract_RejectsUnexpectedOrDuplicateEntries(string entry)
    {
        var root = Directory.CreateTempSubdirectory("mempulse-update-test-").FullName;
        try
        {
            var archive = Path.Combine(root, "update.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                foreach (var name in new[] { "MemPulse.exe", "MemPulse.Helper.exe", entry })
                {
                    using var stream = zip.CreateEntry(name).Open();
                    stream.WriteByte(42);
                }
            }
            var destination = Path.Combine(root, "payload");
            Assert.Throws<InvalidDataException>(() => PortableUpdater.Extract(archive, destination,
                "MemPulse.exe", "MemPulse.Helper.exe"));
            Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
