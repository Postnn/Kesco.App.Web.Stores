using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Источник значения в порядке обработки StoresPageHelper.</summary>
public enum StoreOrigin
{
    /// <summary>Значение по умолчанию.</summary>
    Default,
    /// <summary>Подсказка из URL с префиксом.</summary>
    Suggested,
    /// <summary>Настройка текущего сотрудника.</summary>
    Saved,
    /// <summary>Значение, переданное явно.</summary>
    Direct
}

/// <summary>Значение и происхождение параметра. Доступ к данным проверяется отдельно.</summary>
public sealed record StoreValue(string? Text, StoreOrigin Origin)
{
    /// <summary>Передано непустое ограничение без подчёркивания.</summary>
    public bool Fixed => Origin == StoreOrigin.Direct && !string.IsNullOrEmpty(Text);
}

/// <summary>Общий разбор параметров страниц Stores. Значения декодируются один раз.</summary>
public sealed class StoreParameters(Uri address)
{
    private readonly Dictionary<string, StringValues> _query = QueryHelpers.ParseQuery(address.Query);

    /// <summary>Читает только запрошенный ключ и отличает отсутствие от пустого значения.</summary>
    public string? Read(string key)
    {
        if (!_query.TryGetValue(key, out var raw)) return null;
        if (raw.Count != 1 || raw.ToString().Length > 4096) throw new FormatException($"Недопустимый параметр {key}.");
        return raw.ToString();
    }

    /// <summary>Вход V4 без настроек. Подсказка действует только при отсутствии прямого ключа.</summary>
    public StoreValue ResolveRequest(string key)
    {
        if (Read(key) is string direct) return new(direct, StoreOrigin.Direct);
        if (Read("_" + key) is string suggested) return new(suggested, StoreOrigin.Suggested);
        return new(null, StoreOrigin.Default);
    }

    /// <summary>Настройки передаются только для режима, где разрешено восстановление.</summary>
    public StoreValue Resolve(string key, string? saved = null, string? fallback = null)
    {
        if (Read(key) is { Length: > 0 } direct) return new(direct, StoreOrigin.Direct);
        if (!string.IsNullOrEmpty(saved)) return new(saved, StoreOrigin.Saved);
        if (Read("_" + key) is string suggested) return new(suggested, StoreOrigin.Suggested);
        return new(fallback, StoreOrigin.Default);
    }

    /// <summary>Код объекта. Отрицательные и повреждённые значения не становятся нулём.</summary>
    public static int Code(string key, string value, int minimum = 1) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id >= minimum
            ? id : throw new FormatException($"Неверный код в параметре {key}.");

    /// <summary>Список ключей с ограничением размера. Неверный элемент отклоняет весь список.</summary>
    public static int[] Codes(string key, string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var parts = text.Split(',');
        if (parts.Length > 500) throw new FormatException($"Слишком много кодов в параметре {key}.");
        return parts.Select(item => Code(key, item.Trim())).Distinct().ToArray();
    }

    /// <summary>Контекст настроек вызывающего приложения.</summary>
    public int ClientId => Code("clid", Read("clid") ?? "0", 0);

    /// <summary>Проверяет календарную дату из URL формата yyyyMMdd.</summary>
    public DateOnly? Date(string key)
    {
        var raw = Resolve(key).Text;
        if (string.IsNullOrEmpty(raw)) return null;
        return DateOnly.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw new FormatException($"Неверная дата в параметре {key}.");
    }
}

/// <summary>Запрошенный режим окна. Параметры адресата не подтверждают право на отправку.</summary>
public sealed record StoreReturnOptions(bool Selection, bool Items, int Mvc, string? CallbackUrl,
    string? Control, string? MultiReturn, string? RequestId)
{
    /// <summary>Отделяет запрос возврата от простого указания формата.</summary>
    public bool RequiresReceiver => Selection || Mvc != 0 || CallbackUrl != null ||
        Control != null || MultiReturn != null || RequestId != null;

    /// <summary>Разбирает параметры без перехода по ссылке или передачи данных.</summary>
    public static StoreReturnOptions Parse(StoreParameters p)
    {
        var selection = p.Read("return") switch
        {
            null or "0" => false,
            "1" => true,
            _ => throw new FormatException("Неверный режим выбора склада.")
        };
        var mvc = p.Read("mvc") switch
        {
            null or "0" => 0,
            "1" => 1,
            "4" => 4,
            _ => throw new FormatException("Неверный режим MVC.")
        };
        var format = p.Read("returnFormat");
        var items = string.Equals(format, "items", StringComparison.OrdinalIgnoreCase);
        if (selection && !string.IsNullOrEmpty(format) && !items)
            throw new FormatException("Неизвестный формат возврата склада.");
        if (mvc != 0 && items)
            throw new FormatException("Несовместимые режимы возврата склада.");
        return new(selection, items, mvc, p.Read("callbackUrl"), p.Read("control"),
            p.Read("multiReturn"), p.Read("requestId"));
    }
}

/// <summary>Вход в карточку склада. При создании конкретный тип важнее группы.</summary>
public sealed record StoreCardEntry(int? Id, string? StoreType, string? Kind, DateOnly? From, DateOnly? To)
{
    /// <summary>Контекст вызывающей формы.</summary>
    public required StoreReturnOptions ReturnOptions { get; init; }

    /// <summary>Раздел досье, из которого открыта карточка.</summary>
    public int? SectionId { get; private init; }

    /// <summary>Контекст настроек вызывающего приложения.</summary>
    public int ClientId { get; private init; }

    /// <summary>Проверяет ключ до разрешения режима создания.</summary>
    public static StoreCardEntry Parse(Uri address)
    {
        var p = new StoreParameters(address);
        var id = p.Read("id") is string raw ? StoreParameters.Code("id", raw, 0) : 0;
        var type = id == 0 ? p.Resolve("StoreType").Text : null;
        return new(id == 0 ? null : id, type,
            id == 0 && string.IsNullOrEmpty(type) ? p.Resolve("StoreKindType").Text : null,
            id == 0 ? p.Date("StoreValidFrom") : null, id == 0 ? p.Date("StoreValidTo") : null)
        {
            ReturnOptions = StoreReturnOptions.Parse(p),
            ClientId = p.ClientId,
            SectionId = p.Read("sectionId") is string section ? StoreParameters.Code("sectionId", section) : null
        };
    }
}

/// <summary>Вход в планирование отчёта. Номер отчёта не является кодом склада.</summary>
public sealed record StoreOrderEntry(int? ReportId, int ClientId)
{
    /// <summary>Коды выделенных складов в порядке первого появления в URL.</summary>
    public int[] Selected { get; private init; } = [];

    /// <summary>Проверяет параметры отчёта.</summary>
    public static StoreOrderEntry Parse(Uri address)
    {
        var p = new StoreParameters(address);
        return new(p.Read("id") is string id ? StoreParameters.Code("id",id) : null, p.ClientId)
        {
            Selected = StoreParameters.Codes("selected", p.Read("selected"))
        };
    }
}

/// <summary>Вход в реквизиты конкретного лица.</summary>
public sealed record StorePersonEntry(int PersonId)
{
    /// <summary>Не допускает запрос реквизитов без кода лица.</summary>
    public static StorePersonEntry Parse(Uri address) =>
        new(StoreParameters.Code("personId", new StoreParameters(address).Read("personId") ?? ""));
}
