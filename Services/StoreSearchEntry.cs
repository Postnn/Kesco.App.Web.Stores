using Clayzor.Lib.Entities.Stores;
using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Безопасное открытие общего поиска. Не исполняет запрос при неподдерживаемом ограничении.</summary>
public sealed record StoreSearchEntry(string Search, int ClientId, int[] Excluded, int? Kind, int[] Types)
{
    /// <summary>Условия, проверенные при входе.</summary>
    public StoreFilter Filter { get; init; } = new();

    /// <summary>Начальный размер страницы.</summary>
    public int PageSize { get; init; } = 50;

    /// <summary>Происхождение параметров для описания ограничений.</summary>
    public StoreCondition[] Conditions { get; init; } = [];

    private static readonly HashSet<string> DeferredKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "StoreValidFrom","StoreValidTo","StoreStorage","StoreName","StoreIban","StoreAccountUnknown",
        "StoreManagerDepartm","StoreAgreement","StoreDepartment","StoreDescription","StoreSrchValidPeriod",
        "StoreSrchValidFrom","StoreSrchValidTo","StoreRprtType","StoreRprtResults","id","personId","selected"
    };

    internal static int[] ParseTypes(string value)
    {
        if (value.Length == 0) return [];
        var parts = value.Split(',');
        if (parts.Length > 500) throw new FormatException("Слишком много типов складов.");
        return parts.Select(x => x.Trim() == "-1" ? -1 : StoreParameters.Code("StoreType", x.Trim())).Distinct().ToArray();
    }

    /// <summary>При старом входе V4 не загружает условия из профиля.</summary>
    public static bool UsesPreferences(Uri address) => !QueryHelpers.ParseQuery(address.Query).Keys
        .Select(x => x.StartsWith('_') ? x[1..] : x)
        .Any(x => StoreConditions.Legacy.Values.Concat(["StoreExcept","StoreKindType","StoreType","StoreActual",
            "StoreNoName","StoreSize","StoreHowSearch"]).Contains(x,StringComparer.OrdinalIgnoreCase));
    /// <summary>Посторонние параметры игнорируются. CLID задаёт только контекст настроек.</summary>
    public static StoreSearchEntry Parse(Uri address) => Parse(address,null);

    internal static void CheckTextConflict(StoreParameters parameters)
    {
        var old = parameters.ResolveRequest("Search");
        var modern = parameters.ResolveRequest("StoreSrchText");
        if (old.Fixed && modern.Fixed && old.Text != modern.Text)
            throw new FormatException("Смешаны несовместимые параметры Search и StoreSrchText.");

        var mode = parameters.Read("StoreSrchTextMode");
        if (string.IsNullOrEmpty(mode)) return;
        var number = StoreParameters.Code("StoreSrchTextMode", mode, 0);
        // Проверка пустоты не использует поисковую строку. Нельзя потерять обязательный Search.
        if (old.Fixed && number is 23 or 24)
            throw new FormatException("Смешаны несовместимые параметры Search и StoreSrchTextMode.");
        if (parameters.Read("StoreHowSearch") is string how && number != StoreConditions.LegacyTextMode(how))
            throw new FormatException("Смешаны несовместимые параметры StoreHowSearch и StoreSrchTextMode.");
    }

    /// <summary>Вход обычного каталога с настройками выбранного CLID.</summary>
    public static StoreSearchEntry Parse(Uri address, IReadOnlyDictionary<string,string>? saved) =>
        Parse(address,saved,DateOnly.FromDateTime(DateTime.Today));

    /// <summary>Применяет календарный день на момент открытия, в том числе для старого StoreActual.</summary>
    public static StoreSearchEntry Parse(Uri address, IReadOnlyDictionary<string,string>? saved, DateOnly today) =>
        Parse(address,saved,today,null);

    /// <summary>Вход формы с каталогом проверенных условий.</summary>
    public static StoreSearchEntry Parse(Uri address, IReadOnlyDictionary<string,string>? saved, DateOnly today,
        StoreQueryCatalog? catalog) => Parse(address,saved,today,catalog,null);

    internal static StoreSearchEntry Parse(Uri address,IReadOnlyDictionary<string,string>? saved,DateOnly today,
        StoreQueryCatalog? catalog,StoreDelivery? delivery)
    {
        var query = QueryHelpers.ParseQuery(address.Query);
        var parameters = new StoreParameters(address);
        CheckTextConflict(parameters);
        var client = parameters.ClientId;
        if (StoreReturnOptions.Parse(parameters).RequiresReceiver && delivery?.Selection!=true)
            throw new FormatException("Режим выбора склада пока недоступен.");
        var lists = new[] { "StoreExcept", "_StoreExcept", "StoreSrchExceptions", "_StoreSrchExceptions" }
            .Select(parameters.Read).Where(x => !string.IsNullOrEmpty(x)).ToArray();
        if (lists.Sum(x => 1 + x!.Count(c => c == ',')) > 500)
            throw new FormatException("Допустимо не более 500 исключений.");
        var excluded = lists.SelectMany(x => StoreParameters.Codes("StoreExcept", x)).Distinct().ToArray();
        foreach (var key in query.Keys)
        {
            var name = key.StartsWith('_') ? key[1..] : key;
            if (name.Equals("StoreExcept", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("StoreSrchExceptions", StringComparison.OrdinalIgnoreCase)) continue;
            if (DeferredKeys.Contains(name))
                throw new FormatException($"Условие «{key}» пока не поддерживается. Поиск без него не выполняется.");
        }
        var text = parameters.ResolveRequest("Search").Text ?? "";
        if (text.Length > 255) throw new FormatException("Введите не более 255 символов.");
        var kindValue = parameters.ResolveRequest("StoreKindType").Text;
        int? kind = null;
        if (kindValue is not null)
        {
            if (!int.TryParse(kindValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var group)
                || group == int.MinValue) throw new FormatException("Неверная группа типов складов.");
            kind = group;
        }
        var typeValue = parameters.ResolveRequest("StoreType").Text;
        var types = kind.HasValue ? [] : ParseTypes(typeValue ?? "");
        var preferences = UsesPreferences(address) ? saved : null;
        var entry=new StoreConditions(parameters,preferences,today).Apply(new(text,client,excluded,kind,types));
        if (entry.Filter.Query!=null && catalog?.Configured!=true)
            throw new FormatException("Каталог дополнительных условий склада не настроен. Поиск без условия не выполняется.");
        return entry;
    }
}
