using System.Globalization;
using Clayzor.Lib.Entities.Stores;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Применённое условие и его источник. Редактируется только общий текст текущей формы.</summary>
public sealed record StoreCondition(string Key, StoreValue Value, bool Editable, bool Applied);

internal sealed class StoreConditions(StoreParameters p, IReadOnlyDictionary<string,string>? saved, DateOnly today)
{
    internal static readonly Dictionary<string,string> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Text"]="Text", ["Stores"]="Store", ["Valid"]="Valid", ["Type"]="Type", ["Storage"]="Storage",
        ["Name"]="Name", ["Iban"]="Iban", ["Keeper"]="Keeper", ["Manager"]="Manager",
        ["MngrDpt"]="ManagerDepartment", ["Rsrc"]="Resource", ["Agrmnt"]="Agreement",
        ["Dprt"]="Department", ["Descr"]="Description"
    };
    internal static readonly Dictionary<string,string> Legacy = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Manager"]="StoreManager", ["Keeper"]="StoreKeeper", ["Rsrc"]="StoreResource",
        ["Agrmnt"]="StoreContract", ["Storage"]="StoreResidence", ["Text"]="Search"
    };
    internal List<StoreCondition> Conditions { get; } = [];
    private readonly Dictionary<string,StoreValue> _values = new();
    private string[] _checked = [];

    private StoreValue Get(string key)
    {
        if (_values.TryGetValue(key,out var known)) return known;
        var direct = p.ResolveRequest(key);
        if (key.StartsWith("StoreSrch",StringComparison.Ordinal) && direct.Text == "" && key != "StoreSrchValid")
        {
            var hint = p.Read("_"+key);
            direct = hint == null ? new(null,StoreOrigin.Default) : new(hint,StoreOrigin.Suggested);
        }
        if (direct.Origin != StoreOrigin.Direct && saved != null && saved.TryGetValue(key,out var stored))
            direct = new(stored,StoreOrigin.Saved);
        return _values[key] = direct;
    }

    private (string Value,int Mode,bool Active) Read(string suffix, int fallback)
    {
        var key = "StoreSrch"+suffix;
        var modeKey = key+"Mode";
        var mode = Get(modeKey);
        var value = Get(key);
        if (Legacy.TryGetValue(suffix,out var old) && p.ResolveRequest(old).Origin != StoreOrigin.Default)
        {
            var legacy = p.ResolveRequest(old);
            if (suffix != "Text" && (value.Origin != StoreOrigin.Default || mode.Origin != StoreOrigin.Default))
                throw Conflict();
            // Приоритет у прямого текста. Конфликт двух прямых значений проверен до SQL.
            if (!value.Fixed || legacy.Fixed)
            {
                if (legacy.Origin == StoreOrigin.Suggested && value.Origin == StoreOrigin.Suggested &&
                    legacy.Text != value.Text) throw Conflict();
                key = old;
                value = legacy;
            }
        }
        // Прямое ограничение не наследует исключение или проверку наличия из профиля.
        if (value.Fixed && mode.Origin is StoreOrigin.Saved or StoreOrigin.Suggested)
            mode = new(null,StoreOrigin.Default);
        if (suffix == "Text" && p.Read("StoreHowSearch") != null && mode.Origin == StoreOrigin.Suggested)
            mode = new(null,StoreOrigin.Default);
        var active = value.Origin is StoreOrigin.Direct or StoreOrigin.Suggested ||
            mode.Origin is StoreOrigin.Direct or StoreOrigin.Suggested || _checked.Contains(Fields[suffix],StringComparer.OrdinalIgnoreCase);
        var n = !active || string.IsNullOrEmpty(mode.Text) ? fallback : StoreParameters.Code(modeKey,mode.Text,0);
        // Даже числовая подсказка не должна добавлять сравнение по ID к прямому режиму пустоты.
        if (key == "Search" && value.Origin == StoreOrigin.Suggested && mode.Fixed && n is 23 or 24)
            value = new(null,StoreOrigin.Default);
        if (value.Origin != StoreOrigin.Default || mode.Origin != StoreOrigin.Default || active)
            Conditions.Add(new(key,value,suffix=="Text",active));
        if (mode.Origin != StoreOrigin.Default) Conditions.Add(new(modeKey,mode,false,active));
        return (value.Text ?? "",n,active);
    }

    internal static FormatException Conflict() => new("Смешаны несовместимые условия старого и нового поиска.");

    private StoreList? List(string key)
    {
        var (value,mode,active) = Read(key,1);
        if (!active) return null;
        if (mode >= 3 && value.Length != 0 && Get("StoreSrch"+key).Fixed) throw Conflict();
        if (mode is <1 or >4 || mode <= 2 && value.Length == 0) throw new FormatException("Не задано условие " + key);
        var ids = key == "Type" ? StoreSearchEntry.ParseTypes(value) : StoreParameters.Codes(key,value);
        return new(mode,ids);
    }

    internal static int LegacyTextMode(string how) => how == "0" ? 17 : 15;

    private StoreText? Text(string key)
    {
        var (value,mode,active) = Read(key,11);
        if (!active) return null;
        if (key == "Text" && !Get("StoreSrchTextMode").Fixed && p.ResolveRequest("StoreHowSearch").Text is {} how)
            mode = LegacyTextMode(how);
        if (mode == 10010 && key == "Name") mode = 10021;
        if (mode is <11 or >24 && !(mode == 10021 && key == "Name") || value.Length > 255)
            throw new FormatException("Недопустимый режим или длина текста.");
        return new(mode,value);
    }

    private StoreValidity? Valid()
    {
        var (value,mode,active) = Read("Valid",0);
        if (p.ResolveRequest("StoreActual").Text is {} actual)
        {
            if (active) throw Conflict();
            if (actual is "0" or "1")
            {
                Conditions.Add(new("StoreSrchValid",new(today.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture),StoreOrigin.Default),false,true));
                return new(actual=="1" ? 0 : 1,today);
            }
            if (actual.Length != 8) throw new FormatException("Ожидается дата yyyyMMdd.");
            value = actual;
        }
        else if (!active) return null;
        if (mode > 4) throw new FormatException("Недопустимый режим срока действия.");
        if (mode < 4 && value == "" && Get("StoreSrchValid").Text == null)
        {
            Conditions.Add(new("StoreSrchValid",new(today.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture),StoreOrigin.Default),false,true));
            return new(mode,today);
        }
        if (mode == 4 || value == "") return new(mode,null);
        if (!DateOnly.TryParseExact(value,["yyyyMMdd","dd.MM.yyyy"],CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
            throw new FormatException("Недопустимая дата.");
        return new(mode,date);
    }

    internal StoreSearchEntry Apply(StoreSearchEntry entry)
    {
        _checked = (Get("StoreSrchChecked").Text ?? "").Split([' ',','],StringSplitOptions.RemoveEmptyEntries);
        var query = p.ResolveRequest("StoreSrchQuery");
        // Пустой прямой Query остаётся обязательным и отклоняется ниже.
        if (query.Origin!=StoreOrigin.Direct)
            query=p.Resolve("StoreSrchQuery",saved?.GetValueOrDefault("StoreSrchQuery"));
        var applied=query.Origin is StoreOrigin.Direct or StoreOrigin.Suggested || _checked.Contains("Query",StringComparer.OrdinalIgnoreCase);
        int[]? additional=applied?StoreParameters.Codes("StoreSrchQuery",query.Text):null;
        if (additional is {Length:0}) throw new FormatException("Не выбрано дополнительное условие склада.");
        if (query.Origin != StoreOrigin.Default) Conditions.Add(new("StoreSrchQuery",query,false,applied));
        if (_checked.Any(x => !x.Equals("Query",StringComparison.OrdinalIgnoreCase) && !Fields.Values.Contains(x,StringComparer.OrdinalIgnoreCase))) throw new FormatException("Дополнительное условие недоступно.");
        if (Get("StoreSrchResults").Origin != StoreOrigin.Default && p.ResolveRequest("StoreSize").Origin != StoreOrigin.Default)
            throw Conflict();
        var sort = StorePreferenceSession.Sort(Get("StoreSrchSort").Text ?? "");
        var size = p.ResolveRequest("StoreSize").Text ?? Get("StoreSrchResults").Text;
        var limit = string.IsNullOrEmpty(size) ? 50 : StoreParameters.Code("StoreSize",size);
        if (limit > 999) throw new FormatException("Размер страницы превышает 999.");
        var name = Text("Name");
        if (p.ResolveRequest("StoreNoName").Text is {} unknown)
        {
            if (unknown != "1" || name != null) throw Conflict();
            name = new(10021,"");
        }
        var filter = new StoreFilter(Text("Text"),List("Stores"),Valid(),List("Type"),List("Storage"),
            name,Text("Iban"),List("Keeper"),List("Manager"),List("MngrDpt"),List("Rsrc"),
            List("Agrmnt"),Text("Dprt"),Text("Descr"),Query:additional,Sort:sort);
        if (filter.Type != null && (entry.Kind.HasValue || entry.Types.Length > 0)) throw Conflict();
        foreach (var key in new[]{"StoreActual","StoreNoName","StoreHowSearch","StoreKindType","StoreType","StoreSize",
            "StoreExcept","_StoreExcept","StoreSrchExceptions","_StoreSrchExceptions","StoreSrchResults","StoreSrchSort","StoreSrchFields","StoreSrchChecked"})
        {
            var v = key.Contains("Except") ? new StoreValue(p.Read(key),key.StartsWith('_') ? StoreOrigin.Suggested : StoreOrigin.Direct) : Get(key);
            if (key == "StoreSrchSort" && v.Text != null)
            {
                Conditions.Add(new(key,v with { Text=sort },false,sort.Length != 0));
                continue;
            }
            if (key == "StoreHowSearch" && v.Origin == StoreOrigin.Suggested && Get("StoreSrchTextMode").Fixed)
                continue;
            if (v.Text != null) Conditions.Add(new(key,v,false,key != "StoreType" || !entry.Kind.HasValue));
        }
        return entry with { Filter=filter, Search=filter.Text?.Value ?? "", PageSize=limit, Conditions=Conditions.ToArray() };
    }
}
