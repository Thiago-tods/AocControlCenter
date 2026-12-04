using System.IO;
using AocControlCenter.App.Localization;
using AocControlCenter.App.Services;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Preferences;
using AocControlCenter.Core.Profiles;

namespace AocControlCenter.App.Tests;

/// <summary>Validation, import and service messages are shown in the current language, and copies of built-in profiles are named in it.</summary>
public class ProfileMessageLocalizationTests
{
    private static LocalizationManager Loc(string language) { var l = new LocalizationManager(); l.SetLanguage(language); return l; }

    [Fact]
    public void Every_issue_code_file_error_and_setting_has_a_translation_in_both_languages()
    {
        var en = Loc(AppLanguages.English);
        var pt = Loc(AppLanguages.PortugueseBrazil);
        var keys = Enum.GetValues<ProfileIssueCode>().Select(c => $"Issue.{c}")
            .Concat(Enum.GetValues<ProfileFileError>().Select(e => $"File.{e}"))
            .Concat(Enum.GetValues<ProfileSetting>().Select(s => $"Setting.{s}"))
            .Concat(["Result.Busy", "Result.NothingToRestore", "App.StartupFailed", "App.AlreadyRunning", "About.Hardware", "About.Privacy", "Profiles.CopySuffix"]);
        foreach (var key in keys)
        {
            Assert.DoesNotContain("[", en[key]);                       // a missing key renders as [key]
            Assert.DoesNotContain("[", pt[key]);
            Assert.NotEqual(en[key], pt[key]);
        }
    }

    [Fact]
    public void A_validation_finding_is_shown_in_the_current_language()
    {
        var issue = new ProfileIssue(true, ProfileSetting.GreenGain, ProfileIssueCode.FeatureUnsupported, "Green gain is not supported by this monitor.");
        Assert.Equal("Green gain is not supported by this monitor.", ProfileMessages.Issue(Loc(AppLanguages.English), issue));
        Assert.Equal("Ganho de verde não é compatível com este monitor.", ProfileMessages.Issue(Loc(AppLanguages.PortugueseBrazil), issue));
    }

    [Fact]
    public async Task Import_and_validation_exceptions_are_translated_other_exceptions_keep_their_text()
    {
        using var rig = new ProfileRig();
        await rig.Catalog.LoadAsync();
        var pt = Loc(AppLanguages.PortugueseBrazil);

        var bad = await Assert.ThrowsAsync<InvalidDataException>(() => rig.Catalog.ImportAsync("{ not json"));
        Assert.Equal("O arquivo não é um arquivo de perfil válido.", ProfileMessages.Error(pt, bad));

        var tooLong = await Assert.ThrowsAsync<InvalidDataException>(() => rig.Catalog.CreateAsync(new string('n', 61)));
        Assert.Equal("Informe um nome de 1 a 60 caracteres que nenhum outro perfil use.", ProfileMessages.Error(pt, tooLong));

        Assert.Equal("disk full", ProfileMessages.Error(pt, new IOException("disk full")));
    }

    [Fact]
    public void Fixed_service_results_and_rejections_are_translated()
    {
        var pt = Loc(AppLanguages.PortugueseBrazil);
        Assert.Equal("Outro perfil está sendo aplicado.", ProfileMessages.Result(pt, new ProfileExecutionResult { Status = ProfileExecutionStatus.Rejected, Message = ProfileApplicationService.BusyMessage }));
        Assert.Equal("Não há nada para restaurar.", ProfileMessages.Result(pt, new ProfileExecutionResult { Status = ProfileExecutionStatus.Rejected, Message = ProfileApplicationService.NothingToRestoreMessage }));
        var rejected = new ProfileExecutionResult
        {
            Status = ProfileExecutionStatus.Rejected, Message = "English fallback",
            Issues = [new(true, ProfileSetting.Executable, ProfileIssueCode.InvalidExecutable, "x"), new(false, ProfileSetting.GreenGain, ProfileIssueCode.FeatureUnverified, "w")],
        };
        Assert.Equal("O programa deve ser um nome de arquivo como cs2.exe, não um caminho.", ProfileMessages.Result(pt, rejected));   // warnings are not part of a rejection
    }

    [Fact]
    public async Task Duplicating_a_built_in_profile_names_the_copy_in_the_current_language()
    {
        using var rig = new ProfileRig();
        using var engine = rig.Engine(rig.Service);
        var loc = Loc(AppLanguages.PortugueseBrazil);
        var vm = new ProfilesViewModel(rig.Catalog, rig.State, engine, rig.Service, rig.History, new FakeGate(), new MemorySettings(), rig.Session, new FakeFilePicker(), loc, new OperationLog());
        await DisplayRig.Until(() => vm.Cards.Count == 4);

        await vm.Cards.Single(c => c.Profile.Id == DefaultProfiles.GamingId).DuplicateCommand.ExecuteAsync();
        await vm.Cards.Single(c => c.Profile.Id == DefaultProfiles.GamingId).DuplicateCommand.ExecuteAsync();
        await DisplayRig.Until(() => rig.Catalog.Profiles.Count == 6);

        var copies = rig.Catalog.Profiles.Where(p => p.Kind == ProfileKind.Custom && p.Id != DefaultProfiles.CustomId).ToList();
        Assert.Equal(2, copies.Count);
        Assert.Contains(copies, c => c.Name == "Jogos (cópia)");
        Assert.Contains(copies, c => c.Name == "Jogos (cópia 2)");
        Assert.All(copies, c => Assert.Equal("1280 × 960 a 120 Hz para CS2 e jogos competitivos.", c.Description));   // a user profile keeps the text it was shown with
        Assert.Equal("Gaming", rig.Catalog.Get(DefaultProfiles.GamingId)!.Name);                                    // the built-in is untouched
    }

    [Fact]
    public async Task Duplicating_in_english_still_says_copy_and_keeps_names_within_the_limit()
    {
        using var rig = new ProfileRig();
        using var engine = rig.Engine(rig.Service);
        var vm = new ProfilesViewModel(rig.Catalog, rig.State, engine, rig.Service, rig.History, new FakeGate(), new MemorySettings(), rig.Session, new FakeFilePicker(), Loc(AppLanguages.English), new OperationLog());
        await DisplayRig.Until(() => vm.Cards.Count == 4);
        var created = await rig.Catalog.CreateAsync(new string('L', 60));
        await DisplayRig.Until(() => vm.Cards.Count == 5);
        await vm.Cards.Single(c => c.Profile.Id == created.Id).DuplicateCommand.ExecuteAsync();
        await DisplayRig.Until(() => rig.Catalog.Profiles.Count == 6);
        var copy = rig.Catalog.Profiles.Single(p => p.Name.EndsWith("(copy)"));
        Assert.True(copy.Name.Length <= ProfileValidator.MaxNameLength);
    }
}
