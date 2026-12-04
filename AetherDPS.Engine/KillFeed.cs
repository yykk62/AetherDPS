using System.Buffers.Binary;
using System.Text;
using AionDpsMeter.Services.PacketProcessing.Routing;

namespace AetherDPS.Engine;

/// <summary>Ein Tod aus dem Todes-Paket: wer, durch wen, mit welchem Skill.</summary>
/// <param name="KillerName">Nur bei Spielern (auch bei dir selbst), sonst null.</param>
/// <param name="KillerMobCode">Nur bei NPCs (z. B. 2950012 = Wache am Teleporter im Abyss), sonst 0.</param>
public sealed record KillInfo(DateTime At, int VictimId, int SkillCode, int KillerId, int KillerServerId,
    string? KillerName, string? KillerGuild, int KillerMobCode)
{
    public bool KillerIsPlayer => !string.IsNullOrEmpty(KillerName);
    public bool HasKiller => KillerId != 0;
}

/// <summary>
/// Liest das Todes-Paket 0x8D04 ganz (RATmeter liest nur das Opfer). Entschlüsselt am 18.10.2026 an einem
/// Mitschnitt im Raumzeit-Riss:
/// <c>Opfer varint | Skill i32 | Täter varint | Server u16 | Name (u8 Länge + UTF-8) | Legion (u8 Länge + UTF-8) |
/// u16 | NPC-Code varint | i32 | Art u16</c>. Bei Spielern stehen Server und Name, bei NPCs der NPC-Code; ohne Täter
/// (außer Sicht gestorben) ist alles 0.
/// </summary>
public sealed class KillFeed
{
    public const ushort Op = 0x8D04;

    public KillFeed(PacketDispatchService dispatch)
    {
        var previous = dispatch.Observer;
        dispatch.Observer = (opcode, data) =>
        {
            previous?.Invoke(opcode, data);
            if (opcode == Op && Parse(data, Clock()) is { } kill)
            {
                Last = kill;
                Killed?.Invoke(kill);
            }
        };
    }

    /// <summary>Vor <c>EntityDied</c> ausgelöst (der Beobachter sieht das Paket zuerst).</summary>
    public event Action<KillInfo>? Killed;

    public KillInfo? Last { get; private set; }

    /// <summary>Uhr – für die Auswertung von Mitschnitten auf Paketzeit umstellbar.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    public static KillInfo? Parse(byte[] data, DateTime at)
    {
        try
        {
            int pos = 0;
            ReadVarint(data, ref pos);   // Länge
            pos += 2;                    // Opcode
            int victim = ReadVarint(data, ref pos);
            int skill = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
            pos += 4;
            int killer = ReadVarint(data, ref pos);
            int server = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
            pos += 2;
            string name = ReadString(data, ref pos);
            string guild = ReadString(data, ref pos);
            pos += 2;
            int mob = ReadVarint(data, ref pos);
            return new KillInfo(at, victim, skill, killer, server, name.Length > 0 ? name : null, guild.Length > 0 ? guild : null, mob);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }
    }

    private static int ReadVarint(byte[] data, ref int pos)
    {
        int value = 0, shift = 0;
        while (true)
        {
            byte b = data[pos++];
            value |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
            shift += 7;
            if (shift > 28) throw new ArgumentException("Varint zu lang");
        }
    }

    private static string ReadString(byte[] data, ref int pos)
    {
        int len = data[pos++];
        if (pos + len > data.Length) throw new ArgumentException("String zu lang");
        var s = Encoding.UTF8.GetString(data, pos, len);
        pos += len;
        return s;
    }
}
