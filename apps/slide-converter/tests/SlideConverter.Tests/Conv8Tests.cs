namespace SlideConverter.Tests;

/// <summary>CONV8: the data folder of its own, a Java the user already has, the size line of a finished row.</summary>
public class Conv8Tests
{
    // ------------------------------------------------------------------ data folder

    [Fact]
    public void The_data_folder_is_not_the_install_folder()
    {
        AppPaths.AppFolderName.Should().NotBe(AppPaths.EarlierFolderName);
        AppPaths.EarlierFolderName.Should().Be("iPathSlideConverter");
    }

    [Fact]
    public void An_earlier_folder_is_copied_once_and_stays_where_it_was()
    {
        using var f = new Fixture();
        var earlier = Path.Combine(f.Root, "earlier");
        Directory.CreateDirectory(Path.Combine(earlier, "engines", "vips", "bin"));
        Directory.CreateDirectory(Path.Combine(earlier, "work", "job"));
        Directory.CreateDirectory(Path.Combine(earlier, "logs"));
        File.WriteAllText(Path.Combine(earlier, "settings.json"), "{\"quality\":\"Smaller\"}");
        File.WriteAllText(Path.Combine(earlier, "uploads.json"), "[]");
        File.WriteAllText(Path.Combine(earlier, "engines", "vips", "bin", "vips.exe"), "program");
        File.WriteAllText(Path.Combine(earlier, "engines", "vips", "installed.json"), "{}");
        File.WriteAllText(Path.Combine(earlier, "work", "job", "tiles.tif"), "patient pixels");
        File.WriteAllText(Path.Combine(earlier, "logs", "a.log"), "line");
        File.WriteAllText(Path.Combine(earlier, "Update.exe"), "installer file");

        f.Paths.AdoptFrom(earlier).Should().Be(5);

        File.ReadAllText(f.Paths.SettingsFile).Should().Contain("Smaller");
        File.Exists(f.Paths.UploadsFile).Should().BeTrue();
        File.ReadAllText(Path.Combine(f.Paths.Engines, "vips", "bin", "vips.exe")).Should().Be("program");
        File.Exists(Path.Combine(f.Paths.Logs, "a.log")).Should().BeTrue();
        // The work folder (patient pixels) and the installer's own files are not taken; nothing is moved.
        Directory.EnumerateFileSystemEntries(f.Paths.Work).Should().BeEmpty();
        File.Exists(Path.Combine(f.Paths.Root, "Update.exe")).Should().BeFalse();
        File.Exists(Path.Combine(earlier, "settings.json")).Should().BeTrue();
        File.Exists(Path.Combine(earlier, "engines", "vips", "bin", "vips.exe")).Should().BeTrue();

        // Done once: a change in the new folder is not overwritten, and a file the user deleted does not come back.
        File.WriteAllText(f.Paths.SettingsFile, "{\"quality\":\"Same\"}");
        File.Delete(f.Paths.UploadsFile);
        f.Paths.AdoptFrom(earlier).Should().Be(0);
        File.ReadAllText(f.Paths.SettingsFile).Should().Contain("Same");
        File.Exists(f.Paths.UploadsFile).Should().BeFalse();
    }

    [Fact]
    public void Nothing_is_taken_over_when_there_is_no_earlier_folder_or_it_is_the_same()
    {
        using var f = new Fixture();
        f.Paths.AdoptFrom(null).Should().Be(0);
        f.Paths.AdoptFrom(Path.Combine(f.Root, "nothing-here")).Should().Be(0);
        File.WriteAllText(f.Paths.SettingsFile, "{}");
        f.Paths.AdoptFrom(f.Paths.Root).Should().Be(0);
        File.Exists(Path.Combine(f.Paths.Root, "adopted.txt")).Should().BeFalse();
    }

    [Fact]
    public void A_file_that_is_already_in_the_new_folder_is_kept()
    {
        using var f = new Fixture();
        var earlier = Path.Combine(f.Root, "earlier");
        Directory.CreateDirectory(earlier);
        File.WriteAllText(Path.Combine(earlier, "settings.json"), "old");
        File.WriteAllText(f.Paths.SettingsFile, "new");
        f.Paths.AdoptFrom(earlier).Should().Be(0);
        File.ReadAllText(f.Paths.SettingsFile).Should().Be("new");
    }

    // ------------------------------------------------------------------ local Java

    [Theory]
    [InlineData("openjdk version \"21.0.13\" 2026-01-20\nOpenJDK Runtime Environment Temurin-21.0.13+2", 21)]
    [InlineData("java version \"17.0.2\" 2022-01-18 LTS", 17)]
    [InlineData("openjdk version \"11.0.22\" 2024-01-16", 11)]
    [InlineData("java version \"1.8.0_391\"\nJava(TM) SE Runtime Environment", 8)]
    [InlineData("openjdk version \"21\" 2023-09-19", 21)]
    [InlineData("openjdk version \"25-ea\" 2025-09-16", 25)]
    [InlineData("Picked up JAVA_TOOL_OPTIONS: -Dx=1\nopenjdk version \"17.0.9\" 2023-10-17", 17)]
    public void The_version_of_java_is_read_from_its_own_answer(string output, int major) =>
        LocalJava.MajorOf(output).Should().Be(major);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a java")]
    [InlineData("Picked up JAVA_TOOL_OPTIONS: -Dversion \"21\"")]
    [InlineData("Error: could not find the JVM")]
    public void Without_a_version_line_there_is_no_version(string? output) =>
        LocalJava.MajorOf(output).Should().BeNull();

    private static string Exe(string folder, string name)
    {
        var dir = Path.Combine(folder, name, "bin");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, OperatingSystem.IsWindows() ? "java.exe" : "java");
        File.WriteAllText(file, "x");
        return file;
    }

    [Fact]
    public void The_first_java_that_is_new_enough_is_used_and_an_old_one_is_skipped()
    {
        using var f = new Fixture();
        var home = Exe(f.Root, "home11");
        var onPath = Exe(f.Root, "path21");
        var asked = new List<string>();
        var finder = new LocalJava(
            env: n => n switch { "JAVA_HOME" => Path.GetDirectoryName(Path.GetDirectoryName(home)), "PATH" => Path.GetDirectoryName(onPath), _ => null },
            programFolders: () => [],
            versionOutput: p => { asked.Add(p); return p == home ? "openjdk version \"11.0.1\"" : "openjdk version \"21.0.1\""; });

        finder.Find().Should().Be(onPath);
        asked.Should().Equal(home, onPath);
        // Remembered for this run: nothing is started again.
        finder.Find().Should().Be(onPath);
        asked.Should().HaveCount(2);
    }

    [Fact]
    public void Java_16_and_no_java_give_none_and_the_vendor_folders_are_searched()
    {
        using var f = new Fixture();
        var vendor = Path.Combine(f.Root, "Vendor");
        var old = Exe(vendor, "jdk-16");
        var none = new LocalJava(_ => null, () => [vendor], p => "openjdk version \"16.0.2\"");
        none.Find().Should().BeNull();
        var current = Exe(vendor, "jdk-21");
        var found = new LocalJava(_ => null, () => [vendor], p => p == old ? "openjdk version \"16.0.2\"" : "openjdk version \"21.0.2\"");
        found.Find().Should().Be(current);
    }

    [Fact]
    public void A_java_that_gives_no_answer_is_not_used()
    {
        using var f = new Fixture();
        var jdk = Exe(f.Root, "broken");
        new LocalJava(n => n == "JAVA_HOME" ? Path.GetDirectoryName(Path.GetDirectoryName(jdk)) : null, () => [], _ => null).Find().Should().BeNull();
    }

    [Fact]
    public void The_download_of_java_is_not_needed_when_the_user_has_one()
    {
        using var f = new Fixture();
        var manifest = new EngineManifest { Components = [new EngineComponent { Id = "jre", Title = "Java", Version = "21", Url = "https://example.invalid/jre.zip", Sha256 = new string('a', 64), Main = "bin/java.exe", Licence = "x", Source = "https://example.invalid", Needed = ["vsi"], Platforms = [EngineManifest.CurrentPlatform()] }] };
        var store = new EngineStore(f.Paths.Engines);
        EngineSet.Locate(manifest, store, _ => null, _ => null, () => "/usr/lib/jvm/x/bin/java").Java.Should().Be("/usr/lib/jvm/x/bin/java");
        EngineSet.Locate(manifest, store, _ => null, _ => null, () => null).Java.Should().BeNull();

        var jdk = Exe(f.Root, "mine");
        var mine = new LocalJava(n => n == "JAVA_HOME" ? Path.GetDirectoryName(Path.GetDirectoryName(jdk)) : null, () => [], _ => "openjdk version \"21.0.1\"");
        var part = new EngineSetupService(manifest, store, f.Log, localJava: mine).Snapshot().Components.Single();
        part.UsesLocal.Should().BeTrue();
        part.Installed.Should().BeTrue();

        var snapshot = new EngineSetupService(manifest, store, f.Log, localJava: mine).Snapshot();
        snapshot.Folder.Should().Be(f.Paths.Engines);

        var without = new EngineSetupService(manifest, store, f.Log, localJava: new LocalJava(_ => null, () => [], _ => null)).Snapshot().Components.Single();
        without.UsesLocal.Should().BeFalse();
        without.Installed.Should().BeFalse();
    }

    // ------------------------------------------------------------------ size line

    [Theory]
    [InlineData(2_000_000_000L, 1_360_000_000L, "1.86 GB → 1.27 GB (68 %)")]
    [InlineData(1_073_741_824L, 1_073_741_824L, "1 GB → 1 GB (100 %)")]
    [InlineData(1_073_741_824L, 1_202_590_843L, "1 GB → 1.12 GB (+12 %)")]
    [InlineData(500_000_000L, 20_000_000L, "476.8 MB → 19.1 MB (4 %)")]
    public void The_size_line_shows_both_sizes_and_the_share(long scanner, long result, string expected) =>
        ConverterService.SizeLine(scanner, result).Should().Be(expected);

    [Fact]
    public void A_bigger_result_says_more_and_an_unknown_scanner_size_says_nothing()
    {
        ConverterService.SizeLine(1000, 1001).Should().EndWith("(+1 %)");
        ConverterService.SizeLine(0, 1000).Should().BeNull();
        ConverterService.SizeLine(1000, -1).Should().BeNull();
    }

    [Fact]
    public async Task A_finished_mirax_row_compares_with_the_file_and_its_folder()
    {
        using var f = new Fixture();
        var mrxs = f.Slide("m.mrxs");
        File.WriteAllBytes(Path.Combine(f.Slides, "m", "Data0001.dat"), new byte[5000]);
        var service = f.Service();
        service.Add([mrxs]);
        service.ConvertAll();
        await service.WaitIdleAsync(CancellationToken.None);
        var item = service.Snapshot().Single();
        item.Status.Should().Be(SlideStatus.Done);
        item.SourceTotalBytes.Should().Be(new FileInfo(mrxs).Length + 5000);
        item.SourceBytes.Should().Be(new FileInfo(mrxs).Length);
    }

    [Fact]
    public async Task A_vsi_row_counts_its_folder_too_and_a_file_of_an_earlier_run_has_no_size_line()
    {
        using var f = new Fixture();
        var vsi = f.Slide("v.vsi");
        File.WriteAllBytes(Path.Combine(f.Slides, "_v_", "stack1.ets"), new byte[7000]);
        var service = f.Service();
        service.Add([vsi]);
        service.ConvertAll();
        await service.WaitIdleAsync(CancellationToken.None);
        service.Snapshot().Single().SourceTotalBytes.Should().Be(new FileInfo(vsi).Length + 7000);

        var back = Path.Combine(f.Slides, "back.dzi.zip");
        File.WriteAllText(back, "x");
        service.AddFinished(back);
        service.Snapshot().Last().SourceTotalBytes.Should().Be(0);
    }
}
