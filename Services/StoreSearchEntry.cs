using Microsoft.AspNetCore.WebUtilities;
using System.Globalization;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Безопасное открытие общего поиска. Не исполняет запрос при неподдерживаемом ограничении.</summary>
public sealed record StoreSearchEntry(string Search, int ClientId, int[] Excluded, int? Kind, int[] Types)
{
    private static readonly HashSet<string> DeferredKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "StoreHowSearch", "StoreActual",
        "StoreNoName", "StoreSize", "StoreResidence", "StoreResource",
        "StoreKeeper", "StoreManager", "StoreContract",
        "StoreValidFrom", "StoreValidTo", "StoreStorage", "StoreName",
        "StoreIban", "StoreAccountUnknown", "StoreManagerDepartm", "StoreAgreement",
        "StoreDepartment", "StoreDescription", "StoreSrchExceptions", "StoreSrchTextMode",
        "StoreSrchText", "StoreSrchValidMode", "StoreSrchValidPeriod", "StoreSrchValidFrom",
        "StoreSrchValidTo", "StoreSrchValid", "StoreSrchTypeMode", "StoreSrchType",
        "StoreSrchStorageMode", "StoreSrchStorage", "StoreSrchNameMode", "StoreSrchName",
        "StoreSrchIbanMode", "StoreSrchIban", "StoreSrchKeeperMode", "StoreSrchKeeper",
        "StoreSrchManagerMode", "StoreSrchManager", "StoreSrchMngrDptMode", "StoreSrchMngrDpt",
        "StoreSrchRsrcMode", "StoreSrchRsrc", "StoreSrchAgrmntMode", "StoreSrchAgrmnt",
        "StoreSrchDprtMode", "StoreSrchDprt", "StoreSrchDescrMode", "StoreSrchDescr",
        "StoreSrchQuery", "StoreSrchResults", "StoreSrchSort", "StoreSrchChecked",
        "StoreSrchStores", "StoreSrchStoresMode", "StoreRprtType", "StoreRprtResults",
        "id", "personId", "selected"
    };

    /// <summary>Посторонние параметры игнорируются. CLID задаёт только контекст настроек.</summary>
    public static StoreSearchEntry Parse(Uri address)
    {
        var query = QueryHelpers.ParseQuery(address.Query);
        var parameters = new StoreParameters(address);
        var client = parameters.ClientId;
        if (StoreReturnOptions.Parse(parameters).RequiresReceiver)
            throw new FormatException("Режим выбора склада пока недоступен.");
        var excluded = new[] { "StoreExcept", "_StoreExcept", "StoreSrchExceptions", "_StoreSrchExceptions" }
            .SelectMany(key => StoreParameters.Codes(key, parameters.Read(key))).Distinct().ToArray();
        if (excluded.Length > 500) throw new FormatException("Допустимо не более 500 исключений.");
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
        int[] types = [];
        if (!kind.HasValue && !string.IsNullOrEmpty(typeValue))
        {
            var parts = typeValue.Split(',');
            if (parts.Length > 500) throw new FormatException("Слишком много типов складов.");
            types = parts.Select(x => x.Trim() == "-1" ? -1 : StoreParameters.Code("StoreType", x.Trim())).Distinct().ToArray();
        }
        return new(text, client, excluded, kind, types);
    }
}
