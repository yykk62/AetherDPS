using System.Buffers.Binary;
using AionDpsMeter.Services.PacketProcessing.Routing;

namespace AetherDPS.Engine;

/// <summary>Eine mögliche Belohnung eines Auftrags: Gegenstand, Anzahl, Chance in Prozent.</summary>
public sealed record CommissionReward(int Item, int Count, int ChancePercent);

/// <summary>Ein Auftrag der Tagesliste.</summary>
/// <param name="Status">1 = offen, 2 = angenommen, 4 = erledigt.</param>
public sealed record Commission(int Id, int Order, int Status, IReadOnlyList<CommissionReward> Rewards)
{
    public const int Open = 1, Accepted = 2, Done = 4;
}

/// <summary>Die Liste der Aufträge, wie sie zuletzt kam.</summary>
public sealed record CommissionList(DateTime At, int CompletedToday, IReadOnlyList<Commission> Entries)
{
    public int Accepted => Entries.Count(e => e.Status == Commission.Accepted);
}

/// <summary>
/// Tägliche Aufträge (5× am Tag, Rückmeldung des Nutzers 18.10.2026). Entschlüsselt am selben Tag aus drei Mitschnitten:
/// Das Spiel schickt die ganze Liste (0x8D1C) beim Laden der Karte und bei jeder Abgabe.
/// <c>u32 ? | u32 heute erledigt | u32 ? | u8 | Auftrag…</c>, je Auftrag
/// <c>(ab dem zweiten: u32 Index) | u32 Nummer | u8 Reihenfolge | u8 | 6 Byte | u8 Status | u8 Anzahl | Belohnungen</c>,
/// je Belohnung <c>u32 Gegenstand | Anzahl varint | u8 | u32 Chance (100 000 000 = 100 %) | u32</c>.
/// Am 17.10. stand „heute erledigt“ abends auf 5, am 18.10. nach dem Reset auf 0 und nach einer Abgabe auf 1. Bleibt lokal.
/// </summary>
public sealed class Commissions
{
    public const ushort OpList = 0x8D1C;
    public const int PerDay = 5;

    /// <summary>
    /// Die Liste setzt nicht mit den Pflichten (09:00) zurück: am 17.10. stand um 00:37 noch 5, am 18.10. um 05:05 schon 0.
    /// Angenommen 05:00; eine Liste von vor diesem Reset gilt als 0 erledigt.
    /// </summary>
    public const int ResetHour = 5;

    public Commissions(PacketDispatchService dispatch)
    {
        var previous = dispatch.Observer;
        dispatch.Observer = (opcode, data) =>
        {
            previous?.Invoke(opcode, data);
            if (opcode == OpList && Parse(data, Clock()) is { } list)
            {
                Current = list;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    public event EventHandler? Changed;

    public CommissionList? Current { get; private set; }

    /// <summary>Uhr – für die Auswertung von Mitschnitten auf Paketzeit umstellbar.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    public static CommissionList? Parse(byte[] data, DateTime at)
    {
        try
        {
            int pos = 0;
            while (data[pos] >= 0x80) pos++;
            pos += 1 + 2;
            var b = data.AsSpan();
            int completed = BinaryPrimitives.ReadInt32LittleEndian(b[(pos + 4)..]);
            pos += 12 + 1;
            var entries = new List<Commission>();
            while (pos + 14 <= data.Length)
            {
                if (entries.Count > 0) pos += 4;   // Index
                int id = BinaryPrimitives.ReadInt32LittleEndian(b[pos..]);
                if (id is < 1_000_000 or > 9_999_999) break;
                int order = data[pos + 4];
                pos += 4 + 2 + 6;
                int status = data[pos], count = data[pos + 1];
                pos += 2;
                var rewards = new List<CommissionReward>();
                for (int r = 0; r < count; r++)
                {
                    int item = BinaryPrimitives.ReadInt32LittleEndian(b[pos..]);
                    pos += 4;
                    int amount = ReadVarint(data, ref pos);
                    pos += 1;
                    int chance = BinaryPrimitives.ReadInt32LittleEndian(b[pos..]);
                    pos += 8;
                    rewards.Add(new CommissionReward(item, amount, chance / 1_000_000));
                }
                entries.Add(new Commission(id, order, status, rewards));
            }
            if (entries.Count == 0 || completed is < 0 or > 50) return null;
            return new CommissionList(at, completed, entries);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static int ReadVarint(byte[] data, ref int pos)
    {
        int value = 0, shift = 0;
        while (true)
        {
            byte x = data[pos++];
            value |= (x & 0x7F) << shift;
            if ((x & 0x80) == 0) return value;
            shift += 7;
            if (shift > 28) throw new IndexOutOfRangeException();
        }
    }
}
