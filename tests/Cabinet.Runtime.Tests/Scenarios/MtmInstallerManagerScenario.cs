using System.IO.Compression;
using System.Security.Cryptography;

namespace Cabinet.Runtime.Tests.Scenarios;

public sealed class MtmInstallerManagerScenario(MtmInstallerManagerScenario.Installed installed)
    : IClassFixture<MtmInstallerManagerScenario.Installed>
{
    private const string Id = "mtm-installer-manager";

    private const string Program = "installer manager.exe";

    private const string LicencePage = "tests/Cabinet.Runtime.Tests/Scenarios/References/mastering-the-mix-licence.png";

    private const string LicenceHeading = "296,146 592,176";

    private const string Reference = "REFERENCE3.vst3";

    private static readonly TimeSpan Opening = TimeSpan.FromMinutes(3);

    [Fact]
    public async Task OpensAndDrawsItsLicenceAgreement()
    {
        using var manager = installed.Harness.Open(installed.Display);
        var window = manager.UntitledWindow(Program, Opening);
        manager.Until(() => manager.Shows(window, LicencePage, LicenceHeading), window, "the licence agreement", Opening);
        manager.Capture(window, "licence");
        await manager.Close();
    }

    [Fact]
    public async Task ReferenceActivatesItsOpenMpRuntimeAndPassesAudio()
    {
        var bridge = installed.Harness.Plugin("VST3", Reference);

        var audio = await installed.Harness.Render(bridge, "", installed.Display);

        Assert.True(audio.Parameters > 0, "REFERENCE 3 exposed no parameters");
        Assert.InRange(audio.Peak, 0.2, 1);
    }

    public sealed class Installed() : InstalledEntry(Id)
    {
        private const string Store = "https://29palms.blob.core.windows.net/mtm-installers/";

        private static readonly (string File, string Sha256)[] SystemLibraries =
        [
            ("libiomp5md.dll", "a9c9ddf4bb1477645120b481a14a9bcb02b8da6eece12032376e33a1ba96d2ea"),
            ("TurboActivate.dll", "8c54c16c22ecdf2f938e0d0c067a1adcea6112349f0aaa172cca479113b766fd"),
        ];

        private const string ReferenceArchive = "reference3-1.0.7-win-vst3.zip";

        private const string ReferenceSha256 = "c03952067328661056cc6ecb3551b7d847b57554783da6dde77624f00ef5b5b6";

        private static readonly string[] ProgramDataFiles = ["reference3-license.dat", "htdemucs.onnx"];

        private protected override async Task Install(Display display)
        {
            await base.Install(display);

            var downloads = Path.Combine(Harness.Artefacts, "downloads");
            Directory.CreateDirectory(downloads);
            using var client = new HttpClient();
            foreach (var (file, sha256) in SystemLibraries.Append((ReferenceArchive, ReferenceSha256)))
            {
                var path = Path.Combine(downloads, file);
                await Downloads.Fetch(client, Store + file, path);
                Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))));
            }

            var driveC = Path.Combine(Harness.Prefix, "drive_c");
            var system32 = Path.Combine(driveC, "windows", "system32");
            var programData = Path.Combine(driveC, "ProgramData", "MasteringTheMix");
            var unpacked = Path.Combine(downloads, "reference");
            Directory.CreateDirectory(programData);
            ZipFile.ExtractToDirectory(Path.Combine(downloads, ReferenceArchive), unpacked);

            foreach (var (file, _) in SystemLibraries)
            {
                File.Copy(Path.Combine(downloads, file), Path.Combine(system32, file));
            }

            File.Copy(Path.Combine(unpacked, "mtm_onnxruntime.dll"), Path.Combine(system32, "mtm_onnxruntime.dll"));
            foreach (var file in ProgramDataFiles)
            {
                File.Copy(Path.Combine(unpacked, file), Path.Combine(programData, file));
            }

            var vst3 = Path.Combine(driveC, "Program Files", "Common Files", "VST3");
            Directory.CreateDirectory(vst3);
            Directory.Move(Path.Combine(unpacked, Reference), Path.Combine(vst3, Reference));
            Directory.Delete(downloads, recursive: true);
            await Harness.Sync(display);
        }
    }
}
