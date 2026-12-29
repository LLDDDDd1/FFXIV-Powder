using Lumina;
using Lumina.Excel.Sheets;
namespace PowderGif;

sealed record CarrierChoice(Carrier Target, int Native, int Shared, int Aliases)
{
    public bool Matches(string query) => query.Length == 0 || Target.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Target.Key.Contains(query, StringComparison.OrdinalIgnoreCase) || Target.Id.ToString() == query.TrimStart('#');
}

sealed class CarrierCatalog
{
    public readonly CarrierChoice[] Clothes;
    public readonly CarrierChoice[] Pets;
    readonly Dictionary<(CarrierKind, uint), CarrierChoice> byId;

    CarrierCatalog(List<(Carrier Target, int Native)> rows)
    {
        var shared = rows.GroupBy(i => (i.Target.Kind, i.Target.Key)).ToDictionary(g => g.Key, g => g.Count());
        var variants = rows.GroupBy(i => (i.Target.Kind, i.Target.Key, i.Target.Variant)).ToDictionary(g => g.Key, g => g.Count());
        var list = rows.Select(r => new CarrierChoice(r.Target, r.Native, shared[(r.Target.Kind, r.Target.Key)],
            variants[(r.Target.Kind, r.Target.Key, r.Target.Variant)])).ToArray();
        Clothes = list.Where(i => !i.Target.Pet).ToArray();
        Pets = list.Where(i => i.Target.Pet).ToArray();
        byId = list.ToDictionary(x => (x.Target.Kind, x.Target.Id));
    }

    public CarrierChoice? Find(Carrier item) => byId.GetValueOrDefault((item.Kind, item.Id));

    public static CarrierCatalog Load(GameData data, CancellationToken token = default)
    {
        static InvalidDataException MissingSheet() => new(L.T("无法读取游戏物品表。", "Game sheets unavailable."));
        var tables = new Dictionary<string, byte[]?>();
        var rows = new List<(Carrier, int)>();
        void Add(Carrier target)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(target.Name)) return;
            if (!tables.TryGetValue(target.Imc, out var table))
                tables[target.Imc] = table = data.GetFile(target.Imc)?.Data;
            if (table == null) return;
            int at;
            try { at = CarrierPlan.Entry(target, table); }
            catch (InvalidDataException) { return; }
            if (table[at] == 0) return;
            rows.Add((target, table[at + 4]));
        }
        foreach (var i in data.GetExcelSheet<Item>() ?? throw MissingSheet())
        {
            if (i.ModelMain == 0 || i.EquipSlotCategory.ValueNullable?.Body != 1) continue;
            Add(new(CarrierKind.Clothing, i.RowId, (int)(i.ModelMain & 0xffff), 0,
                (int)((i.ModelMain >> 16) & 0xffff), i.Name.ToString()));
        }
        foreach (var i in data.GetExcelSheet<Companion>() ?? throw MissingSheet())
        {
            if (i.Model.ValueNullable is not { Type: 3 } m) continue;
            Add(new(CarrierKind.Minion, i.RowId, m.Model, m.Base, m.Variant, i.Singular.ToString()));
        }
        return new(rows);
    }

    public CarrierPlan Resolve(GameData game, Carrier target, CancellationToken token = default)
    {
        var live = Find(target)?.Target;
        if (live == null || live.Model != target.Model || live.Variant != target.Variant || live.Body != target.Body)
            throw new InvalidDataException(L.T("载体数据已更新，请重新选择载体。", "The game data has changed. Please reselect the target."));
        return CarrierPlan.Build(target, path => game.GetFile(path)?.Data, path => game.FileExists(path), token);
    }
}
