using System.Collections.ObjectModel;
using AetherDPS.Engine;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AetherDPS.App.ViewModels;

/// <summary>Ein Gegner in der Liste: Name, Server, Bilanz.</summary>
public sealed partial class PvpOpponentRow : ObservableObject
{
    public required PvpOpponent Opponent { get; init; }
    public required string Name { get; init; }
    public required string Meta { get; init; }
    public required string Score { get; init; }
    public required IBrush ClassBrush { get; init; }
    public Bitmap? ClassIcon { get; init; }
    /// <summary>Er liegt vorn (hat dich öfter getötet als du ihn).</summary>
    public bool Ahead => Opponent.KilledYou > Opponent.KilledByYou;
    [ObservableProperty] private bool isSelected;
}

/// <summary>Ein Tod in der Liste des Gegners.</summary>
public sealed record PvpEventLine(string Time, string Text, string Place, bool YouDied);

/// <summary>
/// Kämpfe → PvP (nur Vorschau): wer dich wie oft getötet hat und wen du wie oft, je Gegner mit Verlauf.
/// Daten aus <see cref="PvpLog"/> (Todes-Paket), alles lokal.
/// </summary>
public sealed partial class PvpViewModel : ObservableObject
{
    private readonly PvpLog log;

    public ObservableCollection<PvpOpponentRow> Rows { get; } = [];
    public ObservableCollection<PvpEventLine> Events { get; } = [];

    /// <summary>Nur in Vorschau-Builds.</summary>
    public bool Available { get; }

    [ObservableProperty] private bool isEmpty = true;
    [ObservableProperty] private string summary = "";
    [ObservableProperty] private string selectedName = "";
    [ObservableProperty] private string selectedMeta = "";
    [ObservableProperty] private IBrush selectedBrush = Brushes.Gray;
    [ObservableProperty] private Bitmap? selectedIcon;
    [ObservableProperty] private string killedYou = "";
    [ObservableProperty] private string killedByYou = "";
    /// <summary>Anteil deiner Kills an allen Toden zwischen euch (0…1) für die Leiste.</summary>
    [ObservableProperty] private double yourShare;
    [ObservableProperty] private string verdict = "";

    public PvpViewModel(PvpLog log, Engine.Updates.UpdateService updates)
    {
        this.log = log;
        Available = updates.PreviewFeatures;
        log.Changed += (_, _) => Dispatcher.UIThread.Post(Load);
        Load();
    }

    public void Load()
    {
        var selected = Rows.FirstOrDefault(r => r.IsSelected)?.Opponent;
        Rows.Clear();
        var all = log.Opponents;
        foreach (var o in all)
        {
            var server = GameText.ServerName(o.ServerId) ?? (o.ServerId > 0 ? $"#{o.ServerId}" : "");
            var cls = o.ClassId > 0 ? GameText.ClassName(o.ClassId, "") : "";
            Rows.Add(new PvpOpponentRow
            {
                Opponent = o,
                Name = o.Name,
                Meta = string.Join(", ", new[] { cls, server }.Where(s => s.Length > 0)),
                Score = Loc.T("pvp.score", o.KilledByYou, o.KilledYou),
                ClassBrush = ClassVisuals.Brush(o.ClassId),
                ClassIcon = ClassVisuals.Icon(o.ClassId),
            });
        }
        IsEmpty = Rows.Count == 0;
        int deaths = all.Sum(o => o.KilledYou), kills = all.Sum(o => o.KilledByYou) + log.UnnamedKills;
        Summary = Loc.T("pvp.summary", kills, deaths, all.Count);
        var again = Rows.FirstOrDefault(r => selected is not null && r.Opponent.Name == selected.Name && r.Opponent.ServerId == selected.ServerId)
            ?? Rows.FirstOrDefault();
        Select(again);
    }

    [RelayCommand]
    private void Select(PvpOpponentRow? row)
    {
        foreach (var r in Rows) r.IsSelected = r == row;
        Events.Clear();
        if (row is null) return;
        var o = row.Opponent;
        SelectedName = o.Name;
        SelectedMeta = string.Join(", ", new[] { row.Meta, o.Guild ?? "" }.Where(s => s.Length > 0));
        SelectedBrush = row.ClassBrush;
        SelectedIcon = row.ClassIcon;
        KilledYou = o.KilledYou.ToString(Loc.Culture);
        KilledByYou = o.KilledByYou.ToString(Loc.Culture);
        int total = o.KilledYou + o.KilledByYou;
        YourShare = total > 0 ? o.KilledByYou / (double)total : 0.5;
        Verdict = o.KilledYou > o.KilledByYou ? Loc.T("pvp.verdict_ahead") : o.KilledYou < o.KilledByYou ? Loc.T("pvp.verdict_behind") : Loc.T("pvp.verdict_even");
        foreach (var e in Enumerable.Reverse(o.Events))
        {
            var skill = e.SkillCode != 0 ? AionDpsMeter.Core.GameData.Services.GameDataProvider.Instance.GetSkillOrDefault(e.SkillCode)?.Name : null;
            if (skill is not null && skill.StartsWith("Unknown", StringComparison.Ordinal)) skill = null;
            var text = e.YouDied
                ? (skill is null ? Loc.T("pvp.ev_died") : Loc.T("pvp.ev_died_skill", skill))
                : (skill is null ? Loc.T("pvp.ev_killed") : Loc.T("pvp.ev_killed_skill", skill));
            var place = e.MapId > 0 ? GameText.DungeonName(e.MapId) ?? Loc.T("pvp.map", e.MapId) : "";
            Events.Add(new PvpEventLine(e.At.ToString("dd.MM. HH:mm", Loc.Culture), text, place, e.YouDied));
        }
    }
}
