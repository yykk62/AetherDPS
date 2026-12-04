using System.Buffers.Binary;

namespace AetherDPS.Engine.Radar;

public enum RadarMove : byte { Spawn, Start, Move, Stop }

/// <summary>Position eines Spielers zu einem Zeitpunkt (Weltkoordinaten, 100 = 1 m).</summary>
public readonly record struct RadarPoint(long Ms, float X, float Y, float Z, RadarMove Kind);

/// <summary>
/// Pakete fürs Bot-Radar, geprüft an einer EU-Aufnahme vom 14.10. und live am 17.10.2026:
/// <list type="bullet">
/// <item><c>0x371B</c> losgehen, <c>0x371C</c> unterwegs (etwa 1×/s), <c>0x371A</c> stehen bleiben:
///   Entity (VarInt), 2 Bytes, dann x, y, z als float. <c>0x371D</c> (10×/s) sind nur Schritte relativ dazu.</item>
/// <item><c>0x3645</c> ein Spieler erscheint: Entity, Name, 8 Bytes später die Position, danach Aussehen
///   und Ausrüstung (für den Vergleich „sieht gleich aus“ als Ganzes verglichen, nicht einzeln gelesen).</item>
/// <item><c>0x3802</c> Skill benutzt: Entity, 1 Byte, Skill-Code (uint32). Kommt auch, wenn der Meter nicht aufzeichnet.</item>
/// </list>
/// </summary>
public static class RadarPackets
{
    public const ushort OpStop = 0x371A, OpStart = 0x371B, OpMove = 0x371C, OpSpawn = 0x3645, OpSkill = 0x3802;

    public readonly record struct Move(int Entity, float X, float Y, float Z, RadarMove Kind);
    public readonly record struct Spawn(int Entity, float X, float Y, float Z, HashSet<ulong> Look);
    public readonly record struct Skill(int Entity, int Code);

    public static Move? ParseMove(ushort opcode, byte[] data)
    {
        RadarMove kind;
        switch (opcode)
        {
            case OpStop: kind = RadarMove.Stop; break;
            case OpStart: kind = RadarMove.Start; break;
            case OpMove: kind = RadarMove.Move; break;
            default: return null;
        }
        int p = Body(data);
        if (p < 0 || !VarInt(data, ref p, out int entity) || entity < 1) return null;
        p += 2;
        if (!Position(data, p, out var x, out var y, out var z)) return null;
        return new Move(entity, x, y, z, kind);
    }

    public static Spawn? ParseSpawn(byte[] data)
    {
        int p = Body(data);
        if (p < 0 || !VarInt(data, ref p, out int entity) || entity < 1) return null;
        p += 4;
        if (p >= data.Length || (data[p] & 1) == 0) return null;
        p++;
        if (!VarInt(data, ref p, out int nameLength) || nameLength is < 1 or > 72) return null;
        p += nameLength;
        if (!Position(data, p + 8, out var x, out var y, out var z)) return null;
        return new Spawn(entity, x, y, z, Look(data, p + 20));
    }

    public const ushort OpDamage = 0x3804;

    /// <summary>
    /// Schadenstreffer (<c>0x3804</c>, Aufbau wie in RATmeters DamagePacketProcessor): Ziel, Schalter (4–7), Flag, Täter,
    /// Skill. Nur Skills, die Schaden machen – Sprint, Ausweichen und Flügel tauchen hier nicht auf (anders als in
    /// <c>0x3802</c>, wo Spieler in der Stadt durch Dauer-Sprinten eine „feste Folge“ bekamen). Skill 0 = Mob-Angriff.
    /// </summary>
    public static Skill? ParseHit(byte[] data)
    {
        int p = Body(data);
        if (p < 0 || !VarInt(data, ref p, out int target)) return null;
        if (!VarInt(data, ref p, out int sw) || (sw & 0x0F) is < 4 or > 7) return null;
        if (!VarInt(data, ref p, out _) || !VarInt(data, ref p, out int actor) || actor < 1 || actor == target) return null;
        if (p + 4 > data.Length) return null;
        int code = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        return code is > 1_000_000 and < 300_000_000 ? new Skill(actor, code) : null;
    }

    /// <summary>Erste Entity-Nummer nach dem Opcode (z. B. eigener Charakter in <c>0x3633</c>).</summary>
    public static int? ParseEntity(byte[] data)
    {
        int p = Body(data);
        return p >= 0 && VarInt(data, ref p, out int entity) && entity > 0 ? entity : null;
    }

    public static Skill? ParseSkill(byte[] data)
    {
        int p = Body(data);
        if (p < 0 || !VarInt(data, ref p, out int entity) || entity < 1) return null;
        p++;
        if (p + 4 > data.Length) return null;
        int code = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        return code is > 1_000_000 and < 300_000_000 ? new Skill(entity, code) : null;
    }

    /// <summary>
    /// Fingerabdruck des Aussehens: Hashes über 6-Byte-Fenster des Pakets nach dem Namen, davon ein fester Teil
    /// (jeder vierte Hash). Zwei Sichtungen desselben Spielers stimmen zu etwa 70 % überein, verschiedene Spieler zu etwa 10 %.
    /// </summary>
    internal static HashSet<ulong> Look(byte[] data, int from)
    {
        var look = new HashSet<ulong>();
        for (int i = Math.Max(0, from); i + 6 <= data.Length; i++)
        {
            ulong h = 1469598103934665603UL;
            for (int k = 0; k < 6; k++) h = (h ^ data[i + k]) * 1099511628211UL;
            if ((h & 3) == 0) look.Add(h);
        }
        return look;
    }

    public static double Similarity(HashSet<ulong>? a, HashSet<ulong>? b)
    {
        if (a is null || b is null || a.Count < 20 || b.Count < 20) return 0;
        int both = 0;
        foreach (var h in a) if (b.Contains(h)) both++;
        return both / (double)(a.Count + b.Count - both);
    }

    private static int Body(byte[] data)
    {
        int p = 0;
        if (!VarInt(data, ref p, out _)) return -1;
        p += 2;
        return p < data.Length ? p : -1;
    }

    private static bool Position(byte[] data, int p, out float x, out float y, out float z)
    {
        x = y = z = 0;
        if (p < 0 || p + 12 > data.Length) return false;
        x = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p));
        y = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p + 4));
        z = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p + 8));
        return Plausible(x) && Plausible(y) && Plausible(z);
    }

    private static bool Plausible(float v) => float.IsFinite(v) && Math.Abs(v) < 2_000_000f;

    private static bool VarInt(byte[] data, ref int p, out int value)
    {
        value = 0;
        for (int shift = 0; shift < 35 && p < data.Length; shift += 7)
        {
            byte b = data[p++];
            value |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
        }
        return false;
    }
}
