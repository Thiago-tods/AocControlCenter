using System.Text;
using AocControlCenter.Core.Display;
using AocControlCenter.Core.Profiles;

namespace AocControlCenter.Core.Tests;

/// <summary>Imported profile files are untrusted input: they are validated, bounded and never executed.</summary>
public class ProfileImportSecurityTests
{
    private static string File1(string profile) => "{ \"schemaVersion\": 1, \"profiles\": [ " + profile + " ] }";
    private static string Id() => "\"id\": \"" + Guid.NewGuid() + "\", ";
    private static string Good(string name = "Imported") => "{ " + Id() + "\"name\": \"" + name + "\", \"monitor\": { \"brightness\": 40 } }";

    private sealed class MemoryStore : IProfileStore
    {
        public ProfileDocument? Doc;
        public Task<ProfileDocument?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Doc);
        public Task SaveAsync(ProfileDocument document, CancellationToken cancellationToken = default) { Doc = document; return Task.CompletedTask; }
        public Task<ProfileState> LoadStateAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProfileState());
        public Task SaveStateAsync(ProfileState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static async Task<(ProfileCatalog Catalog, MemoryStore Store)> CatalogAsync()
    {
        var store = new MemoryStore();
        var catalog = new ProfileCatalog(store, new ProfileValidator());
        await catalog.LoadAsync();
        return (catalog, store);
    }

    [Fact]
    public async Task A_valid_file_imports_with_new_ids_and_never_replaces_existing_profiles()
    {
        var (catalog, _) = await CatalogAsync();
        var ids = catalog.Profiles.Select(p => p.Id).ToHashSet();
        var withBuiltInId = File1("{ \"id\": \"" + DefaultProfiles.GamingId + "\", \"name\": \"Gaming\", \"monitor\": { \"brightness\": 5 } }");
        var added = await catalog.ImportAsync(withBuiltInId);

        Assert.Single(added);
        Assert.DoesNotContain(added[0].Id, ids);                       // the file cannot claim a built-in id
        Assert.Equal("Gaming (2)", added[0].Name);                     // nor a built-in name
        Assert.Equal(4, catalog.Profiles.Count(p => ids.Contains(p.Id)));
        Assert.Equal(25, catalog.Get(DefaultProfiles.NightId)!.Monitor.Brightness);
    }

    public static TheoryData<string, ProfileFileError> RefusedFiles() => new()
    {
        { "{ broken", ProfileFileError.NotJson },
        { "[]", ProfileFileError.Empty },
        { "\"text\"", ProfileFileError.Empty },
        { "{ \"schemaVersion\": 99, \"profiles\": [] }", ProfileFileError.NewerVersion },
        { "{ \"schemaVersion\": \"one\", \"profiles\": [] }", ProfileFileError.InvalidVersion },
        { "{ \"schemaVersion\": 1, \"profiles\": [ { \"id\": \"6a1f0c10-0000-4000-8000-0000000000aa\", \"name\": 5 } ] }", ProfileFileError.Unexpected },
        { "{ \"schemaVersion\": 1, \"profiles\": [ { \"id\": \"6a1f0c10-0000-4000-8000-0000000000aa\", \"name\": \"x\", \"monitor\": { \"brightness\": \"high\" } } ] }", ProfileFileError.Unexpected },
        { "{ \"schemaVersion\": 1, \"profiles\": [ { \"id\": \"6a1f0c10-0000-4000-8000-0000000000aa\", \"name\": \"x\", \"display\": { \"refreshRate\": \"fast\" } } ] }", ProfileFileError.Unexpected },
        { "{ \"schemaVersion\": 1, \"profiles\": [] }", ProfileFileError.NoProfiles },
    };

    [Theory]
    [MemberData(nameof(RefusedFiles))]
    public async Task Malformed_files_are_refused_with_a_reason_and_change_nothing(string json, ProfileFileError expected)
    {
        var (catalog, store) = await CatalogAsync();
        var before = catalog.Profiles.Count;
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => catalog.ImportAsync(json));
        Assert.Equal(expected, ProfileErrorInfo.FileErrorOf(ex));
        Assert.Equal(before, catalog.Profiles.Count);
        Assert.Equal(before, store.Doc!.Profiles.Count);
    }

    [Fact]
    public void Oversized_deep_and_crowded_files_are_refused_before_any_profile_is_built()
    {
        var huge = new string('x', ProfileJson.MaxDocumentLength + 1);
        Assert.Equal(ProfileFileError.TooLarge, ProfileErrorInfo.FileErrorOf(Assert.Throws<InvalidDataException>(() => ProfileJson.Deserialize(huge))));

        var deep = new StringBuilder("{ \"schemaVersion\": 1, \"profiles\": [], \"x\": ");
        for (var i = 0; i < 200; i++) deep.Append('[');
        deep.Append("0");
        for (var i = 0; i < 200; i++) deep.Append(']');
        deep.Append('}');
        Assert.Equal(ProfileFileError.NotJson, ProfileErrorInfo.FileErrorOf(Assert.Throws<InvalidDataException>(() => ProfileJson.Deserialize(deep.ToString()))));

        var many = "{ \"schemaVersion\": 1, \"profiles\": [" + string.Join(",", Enumerable.Range(0, ProfileJson.MaxProfiles + 1).Select(i => Good("p" + i))) + "] }";
        Assert.Equal(ProfileFileError.TooManyProfiles, ProfileErrorInfo.FileErrorOf(Assert.Throws<InvalidDataException>(() => ProfileJson.Deserialize(many))));
    }

    public static TheoryData<string> DangerousProfiles() => new()
    {
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"executableName\": \"..\\\\..\\\\Windows\\\\System32\\\\cmd.exe\" }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"executableName\": \"C:\\\\Windows\\\\notepad.exe\" }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"executableName\": \"/bin/sh\" }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"executableName\": \"game.exe\\u0000.txt\" }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"executableName\": \"  \" }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"" + "n".PadRight(61, 'n') + "\" }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"bad\\u0007name\" }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"description\": \"bell\\u0007\" }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"monitor\": { \"brightness\": 101 } }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"monitor\": { \"contrast\": -1 } }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"display\": { \"width\": 99999, \"height\": 1080 } }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"display\": { \"width\": 1920 } }",
        "{ \"id\": \"6a1f0c10-0000-4000-8000-0000000000bb\", \"name\": \"x\", \"display\": { \"refreshRate\": { \"numerator\": 0, \"denominator\": 0 } } }",
    };

    [Theory]
    [MemberData(nameof(DangerousProfiles))]
    public async Task Invalid_or_dangerous_profiles_are_rejected_whole(string profile)
    {
        var (catalog, _) = await CatalogAsync();
        var json = File1(Good("fine") + "," + profile);                 // one good profile does not smuggle a bad one in
        await Assert.ThrowsAnyAsync<Exception>(() => catalog.ImportAsync(json));
        Assert.DoesNotContain(catalog.Profiles, p => p.Name == "fine");
        Assert.Equal(4, catalog.Profiles.Count);
    }

    [Fact]
    public async Task A_long_description_is_refused_and_unknown_fields_are_ignored()
    {
        var (catalog, _) = await CatalogAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => catalog.ImportAsync(File1("{ " + Id() + "\"name\": \"x\", \"description\": \"" + new string('d', 501) + "\" }")));
        var added = await catalog.ImportAsync(File1("{ " + Id() + "\"name\": \"x\", \"runCommand\": \"calc.exe\", \"onApply\": [\"del /q *\"], \"monitor\": { \"brightness\": 1 } }"));
        Assert.Single(added);                                          // unknown members carry no meaning and are dropped
        Assert.DoesNotContain("calc", catalog.Export(added[0].Id));
    }

    [Fact]
    public void Executable_names_are_only_ever_names_to_compare_never_commands()
    {
        // The model has no field that could hold arguments or a command line; the only text is a bare file name.
        var names = typeof(Profile).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(names, n => n.Contains("Command", StringComparison.OrdinalIgnoreCase) || n.Contains("Argument", StringComparison.OrdinalIgnoreCase) || n.Equals("Script", StringComparison.OrdinalIgnoreCase));
        Assert.True(new ProfileValidator().ValidateDefinition(new Profile { Id = Guid.NewGuid(), Name = "ok", ExecutableName = "cs2.exe" }).IsValid);
        Assert.False(new ProfileValidator().ValidateDefinition(new Profile { Id = Guid.NewGuid(), Name = "ok", ExecutableName = "cmd.exe /c calc" + (char)7 }).IsValid);
    }

    [Fact]
    public void A_version_zero_file_migrates_and_a_current_file_round_trips()
    {
        const string legacy = "{ \"profiles\": [ { \"id\": \"6a1f0c10-0000-4000-8000-0000000000cc\", \"name\": \"Old\", \"resolution\": \"1280x960\", \"refreshHz\": 120, \"brightness\": 30 } ] }";
        var migrated = ProfileJson.Deserialize(legacy);
        Assert.Equal(ProfileDocument.CurrentVersion, migrated.SchemaVersion);
        Assert.Equal(1280, migrated.Profiles[0].Display.Width);
        Assert.Equal(RefreshRate.FromHz(120), migrated.Profiles[0].Display.RefreshRate);
        Assert.Equal(30, migrated.Profiles[0].Monitor.Brightness);

        var again = ProfileJson.Deserialize(ProfileJson.Serialize(migrated));
        Assert.Equal(migrated.Profiles[0].Display, again.Profiles[0].Display);
    }

    [Fact]
    public void The_v1_file_format_is_frozen()
    {
        // A file written by v1.0.0 must keep loading in every 1.x release (see the upgrade policy). Do not edit this fixture.
        const string v1 = """
        { "schemaVersion": 1, "profiles": [ {
            "id": "6a1f0c10-0000-4000-8000-000000000003", "name": "Night", "description": "Reduced brightness. The display mode is left as it is.",
            "kind": "Night", "display": {}, "monitor": { "brightness": 25 }, "modifiedUtc": "2026-12-04T00:00:00+00:00" } ] }
        """;
        var doc = ProfileJson.Deserialize(v1);
        Assert.Equal(DefaultProfiles.NightId, doc.Profiles[0].Id);
        Assert.Equal(ProfileKind.Night, doc.Profiles[0].Kind);
        Assert.Equal(25, doc.Profiles[0].Monitor.Brightness);
    }
}
