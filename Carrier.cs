using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace PowderGif;

public enum CarrierKind { Ghost, Clothing, Minion }

// A saved selection includes its model identity, so a sheet change cannot silently retarget an old scene.
public sealed record Carrier(CarrierKind Kind, uint Id, int Model, int Body, int Variant, string Name,
    bool Hide = false, bool ReplaceEffect = false)
{
    public static readonly Carrier Ghost = new(CarrierKind.Ghost, 0, 137, 0, 1, "", true);
    internal bool Pet => Kind == CarrierKind.Minion;
    internal string Key => Pet ? $"m{Model:D4}b{Body:D4}" : $"e{Model:D4}";
    internal string Root => Pet ? $"chara/monster/m{Model:D4}/obj/body/b{Body:D4}" : $"chara/equipment/e{Model:D4}";
    internal string Imc => Root + (Pet ? $"/b{Body:D4}.imc" : $"/e{Model:D4}.imc");
    internal string Effect(int number) => $"{Root}/vfx/eff/v{(Pet ? 'm' : 'e')}{number:D4}.avfx";
    internal string Label => Kind == CarrierKind.Ghost ? L.T("幽灵套装", "Ghost costume") : Name;
    internal string Code => Kind == CarrierKind.Ghost ? "e0137" : $"{Key} · v{Variant} · #{Id}";
}

sealed record CarrierPlan(string Effect, JsonArray Changes, Dictionary<string, byte[]> Models, bool UseNecks)
{
    // e0137 suppresses head, arms, legs and feet via the set's combined EQP, including the neck fix.
    // Penumbra expects each slot's bits in their original positions.
    const ulong Invisible = 0x03C0170909016001;
    static readonly (string Slot, ulong Mask)[] Masks =
    [
        ("Body", 0xffff), ("Legs", 0xff0000), ("Hands", 0xff000000),
        ("Feet", 0xff00000000), ("Head", 0xffffff0000000000)
    ];

    internal static int Entry(Carrier target, byte[] imc)
    {
        if (target.Kind is not (CarrierKind.Clothing or CarrierKind.Minion) ||
            target.Model is < 1 or > 9999 || (target.Pet && target.Body is < 1 or > 9999) ||
            imc.Length < 10 || target.Variant is < 0 or > 255)
            throw Invalid();
        int count = BitConverter.ToUInt16(imc), parts = BitConverter.ToUInt16(imc, 2);
        if (target.Variant > count || parts != (target.Pet ? 1 : 31) ||
            4 + (count + 1) * BitOperations.PopCount((uint)parts) * 6 > imc.Length)
            throw Invalid();
        return 4 + (target.Pet ? target.Variant : target.Variant * 5 + 1) * 6;
    }

    static InvalidDataException Invalid() => new(L.T("载体或变体数据不可用，请重新选择。", "Carrier or variant unavailable. Select a different target."));

    public static CarrierPlan Build(Carrier target, Func<string, byte[]?> read, Func<string, bool> exists,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var imc = read(target.Imc) ?? throw Invalid();
        int at = Entry(target, imc);
        if (imc[at + 4] != 0 && !target.ReplaceEffect)
            throw new InvalidOperationException(L.T("此载体已有特效，请先在载体页确认替换。", "Confirm replacement of the existing effect in the Target tab."));
        int count = BitConverter.ToUInt16(imc);
        int stride = target.Pet ? 6 : 30;
        var taken = new HashSet<int>();
        for (int i = 4; i < 4 + (count + 1) * stride; i += 6) taken.Add(imc[i + 4]);
        var free = Enumerable.Range(1, 255).FirstOrDefault(i => !taken.Contains(i) && !exists(target.Effect(i)));
        if (free == 0) throw new InvalidDataException(L.T("没有空闲的特效编号。", "No available effect ID."));

        var changes = new JsonArray();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        int flags = BitConverter.ToUInt16(imc, at + 2);
        bool hidePerson = target.Hide && !target.Pet;
        if (target.Hide)
        {
            var paths = target.Pet ? [$"{target.Root}/model/{target.Key}.mdl"] :
                Enumerable.Range(1, 18).Select(n => $"{target.Root}/model/c{n:D2}01{target.Key}_top.mdl").Where(exists).ToArray();
            if (paths.Length == 0) throw Invalid();
            int available = 1023;
            // Only use a bit which is on in every OTHER variant. Never enable new parts on sibling variants.
            for (int i = target.Pet ? 4 : 10; i < 4 + (count + 1) * stride; i += stride)
                if (i != at) available &= BitConverter.ToUInt16(imc, i + 2);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                var model = read(path) ?? throw Invalid();
                files.Add(path, model);
                available &= ~ModelVisibility.Used(model, target.Pet);
            }
            if (available == 0) throw new InvalidDataException(L.T(
                "没有可独立隐藏的模型属性。请保留原模型或换一个载体。",
                "No free visibility flag. Keep the model visible or select another target."));
            int bit = BitOperations.Log2((uint)available);
            flags &= ~(1 << bit);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                files[path] = ModelVisibility.Add(files[path], target.Pet, bit);
            }
            if (hidePerson)
                foreach (var (slot, mask) in Masks)
                    changes.Add(Change("Eqp", new() { ["SetId"] = target.Model, ["Slot"] = slot, ["Entry"] = Invisible & mask }));
        }

        var data = new JsonObject
        {
            ["ObjectType"] = target.Pet ? "Monster" : "Equipment", ["PrimaryId"] = target.Model,
            ["Variant"] = target.Variant, ["Entry"] = new JsonObject
            {
                ["MaterialId"] = imc[at], ["DecalId"] = imc[at + 1], ["AttributeMask"] = flags & 1023,
                ["SoundId"] = flags >> 10, ["VfxId"] = free, ["MaterialAnimationId"] = imc[at + 5]
            }
        };
        if (target.Pet) { data["SecondaryId"] = target.Body; data["BodySlot"] = "Body"; }
        else data["EquipSlot"] = "Body";
        changes.Add(Change("Imc", data));
        return new(target.Effect(free), changes, files, hidePerson);
    }

    static JsonObject Change(string type, JsonObject value) => new() { ["Type"] = type, ["Manipulation"] = value };
}

// Add a variant-controlled attribute to every submesh across all LODs. Existing string references,
// geometry, skinning, shape data and material paths stay intact. All edits are on copies.
static class ModelVisibility
{
    static InvalidDataException Bad() => new(L.T("无法安全隐藏此模型，请关闭隐藏或更换载体。", "Unsupported model layout. Keep it visible or select a different target."));
    static int U16(byte[] b, int p) => BitConverter.ToUInt16(b, p);
    static int I32(byte[] b, int p) => BitConverter.ToInt32(b, p);
    static void Put(byte[] b, int p, int n) => BitConverter.TryWriteBytes(b.AsSpan(p, 4), n);
    static void Increment(byte[] b, int p) => BitConverter.TryWriteBytes(b.AsSpan(p, 2), checked((ushort)(U16(b, p) + 1)));

    readonly record struct Layout(int Header, int Strings, int Used, int Model, int Lods, int Table, int Attributes, int Parts, int Count);

    static Layout Parse(byte[] b)
    {
        if (b.Length < 68 || b[0] is not (5 or 6)) throw Bad();
        int head = 68 + U16(b, 12) * 136, strings = head + 8;
        if (strings > b.Length || I32(b, head + 4) <= 0 || I32(b, head + 4) > b.Length - strings - 56) throw Bad();
        int model = strings + I32(b, head + 4), cursor = strings;
        for (int i = 0; i < U16(b, head); i++)
        {
            int end = Array.IndexOf(b, (byte)0, cursor, model - cursor);
            if (end < 0) throw Bad();
            cursor = end + 1;
        }
        int lods = model + 56 + U16(b, model + 24) * 32;
        int meshes = U16(b, model + 4), attrs = U16(b, model + 6), count = U16(b, model + 8);
        int mesh = lods + 180 + ((b[model + 27] & 16) != 0 ? 120 : 0);
        int table = mesh + meshes * 36;
        int parts = table + attrs * 4 + b[model + 26] * 20;
        if (meshes == 0 || attrs >= 32 || count == 0 || parts + count * 16 > b.Length ||
            parts + count * 16 > I32(b, 16) || U16(b, 12) != meshes) throw Bad();
        for (int i = 0; i < meshes; i++)
        {
            int m = mesh + i * 36;
            if (I32(b, m + 4) > 0 && (U16(b, m + 12) == 0 || U16(b, m + 10) + U16(b, m + 12) > count)) throw Bad();
        }
        return new(head, strings, cursor - strings, model, lods, table, attrs, parts, count);
    }

    public static int Used(byte[] b, bool pet)
    {
        var l = Parse(b);
        int bits = 0;
        for (int i = 0; i < l.Attributes; i++)
        {
            int offset = I32(b, l.Table + 4 * i);
            if (offset < 0 || offset >= l.Used) throw Bad();
            int p = l.Strings + offset;
            var name = Encoding.ASCII.GetString(b, p, Array.IndexOf(b, (byte)0, p, l.Model - p) - p);
            if (name.Length == 8 && name.StartsWith(pet ? "atr_bv_" : "atr_tv_", StringComparison.Ordinal) && name[7] is >= 'a' and <= 'j')
                bits |= 1 << (name[7] - 'a');
        }
        return bits;
    }

    public static byte[] Add(byte[] input, bool pet, int bit)
    {
        var l = Parse(input);
        if (bit is < 0 or > 9) throw Bad();
        byte[] tag = Encoding.ASCII.GetBytes((pet ? "atr_bv_" : "atr_tv_") + (char)('a' + bit) + "\0");
        var b = (byte[])input.Clone();
        // 12 bytes for the string and 4 for the attribute reference maintain buffer alignment.
        void Shift(int at)
        {
            int offset = I32(b, at);
            if (offset == 0) return;
            if (offset < 0 || offset > b.Length) throw Bad();
            Put(b, at, offset + 16);
        }
        Increment(b, l.Header);
        Increment(b, l.Model + 6);
        Put(b, l.Header + 4, I32(b, l.Header + 4) + 12);
        Put(b, 8, I32(b, 8) + 16);
        for (int i = 0; i < 3; i++)
        {
            Shift(16 + 4 * i);
            Shift(28 + 4 * i);
            foreach (int field in new[] {32, 52, 56}) Shift(l.Lods + i * 60 + field);
        }
        for (int i = 0; i < l.Count; i++)
        {
            int p = l.Parts + i * 16 + 8;
            Put(b, p, I32(b, p) | (1 << l.Attributes));
        }
        int insert = l.Table + l.Attributes * 4;
        // The MDL string table is ordered: attributes, bones, materials, shapes.
        // Keep that order for tools that read sequentially, and shift every offset into its tail.
        int split = l.Strings;
        for (int i = 0; i < l.Attributes; i++)
        {
            if (I32(b, l.Table + 4 * i) != split - l.Strings) throw Bad();
            split = Array.IndexOf(b, (byte)0, split, l.Model - split) + 1;
            if (split == 0) throw Bad();
        }
        void Name(int at)
        {
            int old = I32(b, at);
            if (old < split - l.Strings || old >= l.Used) throw Bad();
            Put(b, at, old + tag.Length);
        }
        for (int i = l.Model + 56; i < l.Lods; i += 32) Name(i + 4);
        int names = l.Parts + l.Count * 16 + U16(b, l.Model + 38) * 12;
        int tables = names + (U16(b, l.Model + 10) + U16(b, l.Model + 12)) * 4;
        for (int i = names; i < tables; i += 4) Name(i);
        int boneTables = U16(b, l.Model + 14);
        int shapes = tables + (b[0] == 6 ? boneTables * 4 + U16(b, l.Model + 44) * 2 : boneTables * 132);
        for (int i = 0; i < U16(b, l.Model + 16); i++) Name(shapes + 16 * i);

        var result = new byte[b.Length + 16];
        Array.Copy(b, result, split);
        tag.CopyTo(result, split);
        Array.Copy(b, split, result, split + tag.Length, l.Model - split);
        Array.Copy(b, l.Model, result, l.Model + 12, insert - l.Model);
        Put(result, insert + 12, split - l.Strings);
        Array.Copy(b, insert, result, insert + 16, b.Length - insert);
        return result;
    }
}
