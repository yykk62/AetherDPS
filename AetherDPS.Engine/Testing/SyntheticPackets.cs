using K4os.Compression.LZ4;

namespace AetherDPS.Engine.Testing;

/// <summary>
/// Baut Pakete im AION-2-Format nach (Stand Protokoll Okt. 2026, siehe docs/PROTOKOLL.md).
/// Für Tests und Demo-Mitschnitte – ändert sich das Protokoll, schlagen die Tests an.
/// </summary>
public static class SyntheticPackets
{
    public const ushort OpDamage = 0x3804;

    /// <summary>Keepalive, an dem sich der Stream synchronisiert (0E 00 36 …, 11 Byte).</summary>
    public static byte[] Heartbeat() => [0x0E, 0x00, 0x36, 0, 0, 0, 0, 0, 0, 0, 0];

    public static byte[] Damage(int targetId, int actorId, int skillCode, long damage, bool critical = false)
    {
        var body = new List<byte>();
        AddU16(body, OpDamage);
        AddVarInt(body, (uint)targetId);
        AddVarInt(body, 4);            // switch: 4 = ohne Richtungs-/Flag-Block
        AddVarInt(body, 0);            // unbekanntes Flag
        AddVarInt(body, (uint)actorId);
        AddU32(body, (uint)skillCode);
        body.Add(0);
        AddVarInt(body, critical ? 3u : 1u);
        AddU32(body, 0);
        body.AddRange(new byte[4]);
        AddVarInt(body, 0);
        AddVarInt(body, (uint)damage);
        return Frame(body);
    }

    public const ushort OpMobInfo = 0x3641, OpRemainHp = 0x8D00;

    /// <summary>
    /// Ein Mob erscheint (Code aus mobs.json, z. B. ein Boss) mit maximalem Leben.
    /// Aufbau wie MobPacketProcessor ihn liest: Mob-Code (3 Byte) · 00 00 02 · 01 · varint(HP).
    /// </summary>
    public static byte[] MobInfo(int mobId, int mobCode, long maxHp)
    {
        var body = new List<byte>();
        AddU16(body, OpMobInfo);
        AddVarInt(body, (uint)mobId);
        // Mob-Code muss bei Index 6 des Pakets liegen (der Parser rechnet ab dort)
        while (body.Count < 5) body.Add(0xFE);
        body.Add((byte)mobCode); body.Add((byte)(mobCode >> 8)); body.Add((byte)(mobCode >> 16));
        body.AddRange([0x00, 0x00, 0x02, 0x01]);
        AddVarInt64(body, (ulong)maxHp);
        body.AddRange(new byte[8]);
        return Frame(body);
    }

    /// <summary>Aktuelles Leben eines Mobs.</summary>
    public static byte[] RemainHp(int mobId, long hp)
    {
        var body = new List<byte>();
        AddU16(body, OpRemainHp);
        AddVarInt(body, (uint)mobId);
        AddVarInt(body, 0);
        AddVarInt(body, 0);
        AddVarInt(body, 0);
        for (int i = 0; i < 8; i++) body.Add((byte)((ulong)hp >> (8 * i)));
        return Frame(body);
    }

    /// <summary>Stagger-Leiste eines Bosses (0xE005): Zustand 3 = angekündigt, 2 = läuft, 0 = vorbei.</summary>
    public static byte[] Stagger(int bossId, int max, int current, byte state)
    {
        var body = new List<byte>();
        AddU16(body, 0xE005);
        AddVarInt(body, (uint)bossId);
        body.AddRange([0x03, 0x01]);
        AddU32(body, (uint)max);
        AddU32(body, (uint)current);
        body.Add(state);
        return Frame(body);
    }

    /// <summary>Stagger-Leiste gebrochen (geschafft).</summary>
    public static byte[] StaggerBroken(int bossId)
    {
        var body = new List<byte>();
        AddU16(body, 0xE005);
        AddVarInt(body, (uint)bossId);
        body.AddRange([0x00, 0x03, 0x02, 0x00]);
        return Frame(body);
    }

    /// <summary>Serverwechsel (0x3616) – die Adresse steht als Text im Paket.</summary>
    public static byte[] ServerSwitch(string address)
    {
        var body = new List<byte>();
        AddU16(body, 0x3616);
        body.AddRange([0xDC, 0x10]);
        body.Add((byte)address.Length);
        body.AddRange(System.Text.Encoding.ASCII.GetBytes(address));
        body.AddRange([0x10, 0x34, 0x62, 0x3B, 0x9F, 0x97, 0xAB, 0x0C]);
        return Frame(body);
    }

    /// <summary>Karte laden (0x3621): Zähler, Karten-Id, danach Koordinaten u. Ä.</summary>
    public static byte[] MapLoad(int mapId, uint counter = 1)
    {
        var body = new List<byte>();
        AddU16(body, 0x3621);
        AddU32(body, counter);
        AddU32(body, (uint)mapId);
        body.AddRange(new byte[44]);
        return Frame(body);
    }

    /// <summary>Feldboss-Liste (0x9101): lebende Bosse mit Position, Zeit = seit wann bzw. Respawn (Unix ms).</summary>
    public static byte[] FieldBossList(int map, params (int Slot, bool Alive, long TimeMs)[] entries)
    {
        var body = new List<byte>();
        AddU16(body, 0x9101);
        AddU16(body, 0);
        AddU32(body, (uint)map);
        body.Add((byte)entries.Length);
        foreach (var (slot, alive, time) in entries)
        {
            body.Add(alive ? (byte)1 : (byte)0);
            AddVarInt(body, (uint)slot);
            if (alive) body.AddRange(new byte[12]);
            body.AddRange(BitConverter.GetBytes(time));
        }
        body.AddRange(new byte[3]);
        return Frame(body);
    }

    /// <summary>Pet-Liste beim Login (00 90): aktives Pet, je Pet (Id, Id, Stufe), dann je Pet der Fortschritt.</summary>
    public static byte[] PetList(int active, params (int Pet, int Level, int Progress)[] pets)
    {
        var body = new List<byte>();
        body.AddRange([0x00, 0x90]);
        AddU32(body, (uint)active);
        AddVarInt(body, (uint)pets.Length);
        foreach (var (pet, level, _) in pets)
        {
            AddU32(body, (uint)pet);
            AddU32(body, (uint)pet);
            AddU32(body, (uint)level);
        }
        AddVarInt(body, (uint)pets.Length);
        foreach (var (pet, _, progress) in pets)
        {
            AddU32(body, (uint)pet);
            AddU32(body, (uint)progress);
        }
        return Frame(body);
    }

    /// <summary>Position einer Einheit (3C 37): Einheit, 03, x, y, z.</summary>
    public static byte[] Position(int entityId, float x, float y, float z = 100)
    {
        var body = new List<byte>();
        body.AddRange([0x3C, 0x37]);
        AddVarInt(body, (uint)entityId);
        body.Add(3);
        body.AddRange(BitConverter.GetBytes(x));
        body.AddRange(BitConverter.GetBytes(y));
        body.AddRange(BitConverter.GetBytes(z));
        body.AddRange(new byte[8]);
        return Frame(body);
    }

    /// <summary>Effekt „an“ (2A 38) von <paramref name="caster"/> auf <paramref name="target"/>, mit dem Ort des Wirkers am Ende.</summary>
    public static byte[] EffectOn(int target, int caster, float x, float y, float z = 100)
    {
        var body = new List<byte>();
        body.AddRange([0x2A, 0x38]);
        AddVarInt(body, (uint)target);
        body.Add(1);
        body.Add(0);                    // Typ
        AddVarInt(body, 77);            // Instanz
        AddU32(body, 14020000);         // Effekt
        AddU32(body, 10_000);           // Dauer
        AddU32(body, 0);                // bleibt
        body.AddRange(new byte[8]);     // Serverzeit
        AddVarInt(body, (uint)caster);
        body.AddRange(new byte[6]);
        body.AddRange(BitConverter.GetBytes(x));
        body.AddRange(BitConverter.GetBytes(y));
        body.AddRange(BitConverter.GetBytes(z));
        return Frame(body);
    }

    /// <summary>Bewegung (1A/1B/1C 37): Einheit, 2 Byte, x, y, z, Blickrichtung.</summary>
    public static byte[] Move(ushort opcode, int entityId, float x, float y, float z = 13000)
    {
        var body = new List<byte>();
        AddU16(body, opcode);
        AddVarInt(body, (uint)entityId);
        body.AddRange(opcode == 0x371A ? [0x00, 0x00] : [0x05, 0x03]);
        body.AddRange(BitConverter.GetBytes(x));
        body.AddRange(BitConverter.GetBytes(y));
        body.AddRange(BitConverter.GetBytes(z));
        body.AddRange([0x12, 0x34]);
        return Frame(body);
    }

    /// <summary>Skill benutzt (02 38): Einheit, 00, Skill-Code, Rest.</summary>
    public static byte[] SkillUse(int entityId, int skillCode)
    {
        var body = new List<byte>();
        AddU16(body, 0x3802);
        AddVarInt(body, (uint)entityId);
        body.Add(0);
        AddU32(body, (uint)skillCode);
        body.AddRange(new byte[12]);
        return Frame(body);
    }

    /// <summary>
    /// Ein anderer Spieler erscheint (45 36): Einheit, 4 Byte, Flag, Name, dann Server-Nummer und Position wie im
    /// Spiel 8 Byte nach dem Namen, danach <paramref name="look"/> als Aussehen.
    /// </summary>
    public static byte[] PlayerSpawn(int entityId, string name, int serverId, float x, float y, byte[] look, float z = 13000)
    {
        var body = new List<byte>();
        AddU16(body, 0x3645);
        AddVarInt(body, (uint)entityId);
        body.AddRange([0x20, 0xA4, 0x01, 0x07]);
        body.Add(0x01);
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        AddVarInt(body, (uint)bytes.Length);
        body.AddRange(bytes);
        body.AddRange([0x19, 0xEE, 0xEE, 0xEE]);
        AddU16(body, (ushort)serverId);
        body.AddRange([0xEE, 0xEE]);
        body.AddRange(BitConverter.GetBytes(x));
        body.AddRange(BitConverter.GetBytes(y));
        body.AddRange(BitConverter.GetBytes(z));
        body.AddRange(look);
        return Frame(body);
    }

    /// <summary>LZ4-Container (Opcode FF FF) mit mehreren inneren Paketen.</summary>
    public static byte[] Compressed(params byte[][] inner)
    {
        var plain = inner.SelectMany(p => p).ToArray();
        var target = new byte[LZ4Codec.MaximumOutputSize(plain.Length)];
        int written = LZ4Codec.Encode(plain, target);

        var body = new List<byte> { 0xFF, 0xFF };
        AddU32(body, (uint)plain.Length);
        body.AddRange(target.AsSpan(0, written).ToArray());
        return Frame(body);
    }

    /// <summary>Längenpräfix: varint(L) + Body, mit L = Body-Länge + 4.</summary>
    private static byte[] Frame(List<byte> body)
    {
        var packet = new List<byte>();
        AddVarInt(packet, (uint)(body.Count + 4));
        packet.AddRange(body);
        return packet.ToArray();
    }

    private static void AddU16(List<byte> b, ushort v) { b.Add((byte)v); b.Add((byte)(v >> 8)); }

    private static void AddU32(List<byte> b, uint v)
    {
        for (int i = 0; i < 4; i++) b.Add((byte)(v >> (8 * i)));
    }

    private static void AddVarInt64(List<byte> b, ulong v)
    {
        while (v >= 0x80)
        {
            b.Add((byte)(v | 0x80));
            v >>= 7;
        }
        b.Add((byte)v);
    }

    private static void AddVarInt(List<byte> b, uint v)
    {
        while (v >= 0x80)
        {
            b.Add((byte)(v | 0x80));
            v >>= 7;
        }
        b.Add((byte)v);
    }

    /// <summary>Liste im echten Aufbau (Belohnungen wie am 18.10.2026 gesehen).</summary>
    public static byte[] CommissionList(int completed, params (int Id, int Order, int Status)[] entries)
    {
        var body = new List<byte> { 0x1C, 0x8D };
        body.AddRange(BitConverter.GetBytes(2));
        body.AddRange(BitConverter.GetBytes(completed));
        body.AddRange(BitConverter.GetBytes(44_560));
        body.Add(0);
        for (int i = 0; i < entries.Length; i++)
        {
            if (i > 0) body.AddRange(BitConverter.GetBytes(0xB4 + i));
            body.AddRange(BitConverter.GetBytes(entries[i].Id));
            body.AddRange([(byte)entries[i].Order, (byte)(entries[i].Order > 0 ? 1 : 0), 0, 0, 0, 0, 0, 0, (byte)entries[i].Status, 2]);
            // 200× 531900005 zu 100 %, 38 000 Kinah (gebunden) zu 25 %
            body.AddRange([.. BitConverter.GetBytes(531_900_005), 0xC8, 0x01, 0, .. BitConverter.GetBytes(100_000_000), 0, 0, 0, 0]);
            body.AddRange([.. BitConverter.GetBytes(930_100_001), 0xF0, 0xA8, 0x02, 0, .. BitConverter.GetBytes(25_000_000), 0, 0, 0, 0]);
        }
        int len = body.Count + 2;
        return [(byte)(len & 0x7F | 0x80), (byte)(len >> 7), .. body];
    }
}
