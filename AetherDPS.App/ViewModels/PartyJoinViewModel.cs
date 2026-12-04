using System.Collections.ObjectModel;
using AetherDPS.App.Services;
using AetherDPS.Engine;
using AetherDPS.Engine.Community;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetherDPS.App.ViewModels;

/// <summary>Ein Ausrüstungsteil in der aufgeklappten Karte.</summary>
public sealed record PartyGearRow(string Slot, string Name, IBrush Brush, string Plus);

/// <summary>Karte eines Gruppenmitglieds: erst die Werte aus dem Gruppen-Paket, dann das Profil von NCSOFT.</summary>
public sealed partial class PartyJoinCard : ObservableObject
{
    public PartyJoinCard(PartyMember member, bool isNew)
    {
        Name = member.Name;
        RawServer = member.ServerName;
        Subtitle = string.Join(" · ", new[] { EuServers.Display(member.ServerName), member.Level > 0 ? Loc.T("profile.level", member.Level) : "" }
            .Where(s => s.Length > 0));
        CombatPower = member.CombatPower > 0 ? member.CombatPower.ToString("N0", Loc.Culture) : "–";
        Status = Loc.T("armory.loading", member.Name);
        IsNew = isNew;
        JoinedAt = DateTime.Now;
    }

    public string Name { get; }
    public string RawServer { get; }
    public DateTime JoinedAt { get; }
    [ObservableProperty] private string subtitle;
    [ObservableProperty] private string combatPower;
    [ObservableProperty] private string itemLevel = "–";
    [ObservableProperty] private string enchant = "–";
    [ObservableProperty] private string daevanion = "–";
    [ObservableProperty] private string weapon = "";
    [ObservableProperty] private IBrush weaponBrush = GradeColors.For("");
    [ObservableProperty] private string status;
    [ObservableProperty] private Bitmap? portrait;
    /// <summary>Gerade beigetreten (Marke „neu“ für ein paar Minuten).</summary>
    [ObservableProperty] private bool isNew;
    /// <summary>Aufgeklappt: Ausrüstung und Werte in der Karte.</summary>
    [ObservableProperty] private bool isExpanded;

    public ObservableCollection<PartyGearRow> Gear { get; } = [];

    /// <summary>Kampfkraft aus dem Gruppen-Paket nachziehen (ändert sich z. B. nach einem Ausrüstungswechsel).</summary>
    public void Update(PartyMember member)
    {
        if (member.CombatPower > 0 && Status.Length > 0) CombatPower = member.CombatPower.ToString("N0", Loc.Culture);
    }

    public void Apply(ArmoryProfile? p)
    {
        if (p is null)
        {
            Status = Loc.T("armory.not_found", Name);
            return;
        }
        Status = "";
        Subtitle = string.Join(" · ", new[] { p.ClassName, p.Server, Loc.T("profile.level", p.Level) }.Where(s => !string.IsNullOrEmpty(s)));
        CombatPower = p.CombatPower.ToString("N0", Loc.Culture);
        ItemLevel = p.ItemLevel.ToString("N0", Loc.Culture);
        Enchant = "+" + p.AverageEnchant.ToString("0.0", Loc.Culture);
        Daevanion = p.Boards.Count > 0 ? $"{p.DaevanionPercent} %" : "–";
        if (p.Equipment.FirstOrDefault(i => i.Slot == "MainHand") is { } w)
        {
            Weapon = (w.Enchant > 0 ? $"+{w.Enchant} " : "") + w.Name;
            WeaponBrush = GradeColors.For(w.Grade);
        }
        // Waffe und Rüstung zuerst, dann Schmuck (wie im Reiter Profil)
        Gear.Clear();
        foreach (var i in p.Equipment.OrderBy(i => Armory.IsArmorSlot(i.Slot) ? 0 : 1).ThenBy(i => i.SlotPos))
        {
            var slot = Loc.T("armory.slot." + i.Slot) is var s && !s.StartsWith("armory.", StringComparison.Ordinal) ? s : i.Slot;
            var plus = i.Enchant > 0 || i.Exceed > 0 ? $"+{i.Enchant}{(i.Exceed > 0 ? $" (+{i.Exceed})" : "")}" : "";
            Gear.Add(new PartyGearRow(slot, i.Name, GradeColors.For(i.Grade), plus));
        }
        _ = RemoteImages.GetAsync(p.Portrait).ContinueWith(t =>
        {
            if (t.Result is { } bitmap) Dispatcher.UIThread.Post(() => Portrait = bitmap);
        }, TaskScheduler.Default);
    }
}

/// <summary>
/// Gruppe am Bildschirmrand: immer alle aktuellen Mitglieder (ohne dich), live abgeglichen – wer geht, verschwindet,
/// wer neu ist, bekommt kurz die Marke „neu“. Beitritte blenden das Fenster ein (abschaltbar im Reiter „Gruppe“).
/// Klick auf eine Karte klappt Ausrüstung und Werte auf; „Ganzes Profil“ öffnet den Reiter Profil.
/// </summary>
public sealed partial class PartyJoinViewModel : ObservableObject
{
    private static readonly TimeSpan NewFor = TimeSpan.FromMinutes(3);
    private readonly PartyRoster roster;
    private readonly Armory armory;
    private readonly MeterSettings settings;
    private readonly DispatcherTimer fade = new() { Interval = TimeSpan.FromSeconds(15) };

    public ObservableCollection<PartyJoinCard> Cards { get; } = [];

    /// <summary>Überschrift mit Zahl der Mitglieder (ohne dich).</summary>
    [ObservableProperty] private string title = "";

    /// <summary>Jemand ist neu dazugekommen – Fenster zeigen.</summary>
    public event EventHandler? CardsAdded;

    /// <summary>„Ganzes Profil“ – Profil im Hub öffnen.</summary>
    public event Action<string, string?>? ProfileRequested;

    /// <summary>Fenster schließen (✕ oder Gruppe verlassen).</summary>
    public event EventHandler? Closed;

    public PartyJoinViewModel(PartyRoster roster, Armory armory, MeterSettings settings)
    {
        this.roster = roster;
        this.armory = armory;
        this.settings = settings;
        fade.Tick += (_, _) =>
        {
            foreach (var c in Cards.Where(c => c.IsNew && DateTime.Now - c.JoinedAt > NewFor)) c.IsNew = false;
        };
    }

    public void Start()
    {
        roster.Updated += (_, _) => Dispatcher.UIThread.Post(OnRosterUpdated);
        fade.Start();
    }

    internal void OnRosterUpdated()
    {
        var members = roster.Members.Where(m => !IsSelf(m.Name)).ToList();
        if (members.Count == 0)
        {
            // Gruppe verlassen (nur noch du): Karten weg, Fenster zu
            if (Cards.Count > 0)
            {
                Cards.Clear();
                Closed?.Invoke(this, EventArgs.Empty);
            }
            Title = "";
            return;
        }
        var current = members.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in Cards.Where(c => !current.Contains(c.Name)).ToList()) Cards.Remove(gone);

        // Erster Blick auf die Gruppe: alle zeigen, aber nicht als „neu“ markieren (die waren schon da)
        bool first = Cards.Count == 0;
        bool added = false;
        for (int i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var card = Cards.FirstOrDefault(c => c.Name == member.Name);
            if (card is null)
            {
                card = new PartyJoinCard(member, isNew: !first);
                Cards.Insert(Math.Min(i, Cards.Count), card);
                _ = LoadAsync(card, member);
                added = true;
            }
            else
            {
                card.Update(member);
                int at = Cards.IndexOf(card);
                if (at != i && i < Cards.Count) Cards.Move(at, i);
            }
        }
        Title = Loc.T("party.popup_title", Cards.Count);
        if (added && settings.PartyJoinPopup) CardsAdded?.Invoke(this, EventArgs.Empty);
    }

    private bool IsSelf(string name) => string.Equals(name, settings.CharacterName, StringComparison.Ordinal);

    private async Task LoadAsync(PartyJoinCard card, PartyMember member)
    {
        if (Armory.ServerId(member.ServerName) is not int serverId)
        {
            card.Status = Loc.T("armory.no_server");
            return;
        }
        var profile = await armory.LoadAsync(member.Name, serverId);
        Dispatcher.UIThread.Post(() => card.Apply(profile));
    }

    /// <summary>Karte auf- oder zuklappen (Ausrüstung und Werte).</summary>
    [RelayCommand]
    private void Toggle(PartyJoinCard card) => card.IsExpanded = !card.IsExpanded;

    [RelayCommand]
    private void Open(PartyJoinCard card)
    {
        ProfileRequested?.Invoke(card.Name, card.RawServer);
        Close();
    }

    /// <summary>Fenster schließen; die Karten bleiben und werden weiter abgeglichen.</summary>
    [RelayCommand]
    public void Close()
    {
        foreach (var c in Cards) c.IsExpanded = false;
        Closed?.Invoke(this, EventArgs.Empty);
    }
}
