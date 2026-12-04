using AocControlCenter.App.Localization;
using AocControlCenter.App.Services;
using AocControlCenter.Core.Preferences;
using AocControlCenter.App.Services.Profiles;
using AocControlCenter.App.ViewModels;
using AocControlCenter.Core.Profiles;
using AocControlCenter.Core.Settings;

namespace AocControlCenter.App.Tests;

/// <summary>Built-in profile names and descriptions are translated for display only; ids and stored text never change.</summary>
public class ProfileLocalizationTests
{
    private static LocalizationManager Loc(string language) { var l = new LocalizationManager(); l.SetLanguage(language); return l; }

    private static readonly (Guid Id, string En, string Pt)[] Names =
    [
        (DefaultProfiles.GamingId, "Gaming", "Jogos"), (DefaultProfiles.WorkId, "Work", "Trabalho"),
        (DefaultProfiles.NightId, "Night", "Noite"), (DefaultProfiles.CustomId, "Custom", "Personalizado"),
    ];

    [Fact]
    public void Every_built_in_name_and_description_is_translated_and_the_two_languages_differ()
    {
        var en = Loc(AppLanguages.English);
        var pt = Loc(AppLanguages.PortugueseBrazil);
        foreach (var p in DefaultProfiles.Create(DateTimeOffset.UtcNow))
        {
            var (_, enName, ptName) = Names.Single(n => n.Id == p.Id);
            Assert.Equal(enName, ProfileText.Name(en, p));
            Assert.Equal(ptName, ProfileText.Name(pt, p));
            Assert.Equal(p.Description, ProfileText.Description(en, p.Id, p.Description));       // English text is exactly the stored text
            var ptDesc = ProfileText.Description(pt, p.Id, p.Description);
            Assert.NotEqual(p.Description, ptDesc);
            Assert.False(string.IsNullOrWhiteSpace(ptDesc));
        }
    }

    [Fact]
    public void A_renamed_or_re_described_profile_is_shown_exactly_as_stored_in_every_language()
    {
        var pt = Loc(AppLanguages.PortugueseBrazil);
        Assert.Equal("My games", ProfileText.Name(pt, DefaultProfiles.GamingId, "My games"));
        Assert.Equal("Custom text", ProfileText.Description(pt, DefaultProfiles.GamingId, "Custom text"));
        Assert.Equal("Gaming", ProfileText.Name(pt, Guid.NewGuid(), "Gaming"));               // a user profile that happens to be called Gaming
    }

    [Fact]
    public void Stable_ids_and_stored_english_text_are_unchanged_by_the_translation()
    {
        Assert.Equal("6a1f0c10-0000-4000-8000-000000000001", DefaultProfiles.GamingId.ToString());
        Assert.Equal("6a1f0c10-0000-4000-8000-000000000004", DefaultProfiles.CustomId.ToString());
        Assert.Equal(["Gaming", "Work", "Night", "Custom"], DefaultProfiles.Create(DateTimeOffset.UtcNow).Select(p => p.Name));
    }

    [Fact]
    public async Task Cards_show_the_translation_and_the_persisted_profiles_stay_english()
    {
        using var rig = new ProfileRig();
        using var engine = rig.Engine(rig.Service);
        var loc = Loc(AppLanguages.PortugueseBrazil);
        var vm = new ProfilesViewModel(rig.Catalog, rig.State, engine, rig.Service, rig.History, new FakeGate(), new MemorySettings(), rig.Session, new FakeFilePicker(), loc, new OperationLog());
        await DisplayRig.Until(() => vm.Cards.Count == 4);

        Assert.Equal(["Jogos", "Trabalho", "Noite", "Personalizado"], vm.Cards.Select(c => c.Name));
        Assert.All(vm.Cards, c => Assert.NotEqual(c.Profile.Description, c.Description));
        Assert.Equal(["Gaming", "Work", "Night", "Custom"], rig.Catalog.Profiles.Select(p => p.Name));
        Assert.Equal(["Gaming", "Work", "Night", "Custom"], rig.Store.Document!.Profiles.Select(p => p.Name));
        Assert.Equal(Names.Select(n => n.Id), rig.Catalog.Profiles.Select(p => p.Id));

        loc.SetLanguage(AppLanguages.English);                                                // switching the language retranslates the cards
        await DisplayRig.Until(() => vm.Cards.Select(c => c.Name).SequenceEqual(["Gaming", "Work", "Night", "Custom"]));
    }

    [Fact]
    public async Task The_editor_shows_the_translation_and_saving_it_unchanged_keeps_the_stored_english_text()
    {
        using var rig = new ProfileRig();
        await rig.Catalog.LoadAsync();
        var pt = Loc(AppLanguages.PortugueseBrazil);
        var night = rig.Catalog.Get(DefaultProfiles.NightId)!;
        var editor = new ProfileEditorViewModel(night, isNew: false, pt, _ => true, "");
        Assert.Equal("Noite", editor.Name);
        Assert.NotEqual(night.Description, editor.Description);

        var saved = editor.Build(pt)!;
        Assert.Equal("Night", saved.Name);
        Assert.Equal(night.Description, saved.Description);
        Assert.Equal(DefaultProfiles.NightId, saved.Id);

        editor.Name = "Madrugada";                                                            // a real edit is stored as typed
        Assert.Equal("Madrugada", editor.Build(pt)!.Name);
    }

    [Fact]
    public async Task History_rule_rows_and_the_active_label_use_the_translated_name()
    {
        using var rig = new ProfileRig();
        using var engine = rig.Engine(rig.Service);
        var loc = Loc(AppLanguages.PortugueseBrazil);
        var vm = new ProfilesViewModel(rig.Catalog, rig.State, engine, rig.Service, rig.History, new FakeGate(), new MemorySettings(), rig.Session, new FakeFilePicker(), loc, new OperationLog());
        await DisplayRig.Until(() => vm.Cards.Count == 4);
        await vm.Cards.Single(c => c.Profile.Id == DefaultProfiles.NightId).ApplyCommand.ExecuteAsync();
        await DisplayRig.Until(() => vm.History.Count == 1);
        Assert.Equal("Noite", vm.History[0].Profile);
        await DisplayRig.Until(() => vm.ActiveText == "Noite");
        Assert.Contains("Noite", vm.StatusText);
        Assert.Contains(vm.Rules, r => r.Summary.Contains("Noite") || r.Summary.Contains("Jogos"));
        Assert.Equal("Night", rig.History.Entries[0].ProfileName);                            // the stored history keeps the identity text
    }
}
