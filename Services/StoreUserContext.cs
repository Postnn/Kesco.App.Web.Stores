using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Clayzor.Lib.Entities.Stores;
using Microsoft.AspNetCore.Components.Authorization;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Текущий сотрудник определяется один раз на интерактивную сессию через DS_user.</summary>
public sealed class StoreUserContext(AuthenticationStateProvider auth, [FromKeyedServices("DS_user")] DbManager users)
{
    private Task<Employee?>? _loading;
    private int? _ownerId;
    private string? _login;
    private int _version;

    /// <summary>После отказа текущая сессия может восстановить только первоначального сотрудника.</summary>
    internal void Invalidate()
    {
        _version++;
        CurrentUser = null;
        _loading = null;
        _login = null;
    }

    private async Task<string?> LoginAsync()
    {
        var identity = (await auth.GetAuthenticationStateAsync()).User.Identity;
        return identity is { IsAuthenticated: true } ? identity.Name : null;
    }

    private async Task<string> RequireLoginAsync()
    {
        var login = await LoginAsync();
        if (string.IsNullOrWhiteSpace(login) ||
            (_login != null && !string.Equals(_login,login,StringComparison.OrdinalIgnoreCase)))
        {
            Invalidate();
            throw new UnauthorizedAccessException("Не подтверждён сотрудник. Повторно откройте форму.");
        }
        return login;
    }

    /// <summary>Каталог текущего окна. Сопоставления поступают только из серверной регистрации.</summary>
    internal StoreQueryCatalog Catalog(IEnumerable<StoreQueryRule> rules) => new(users,rules,RequireLoginAsync);

    /// <summary>Настройки окна на том же DS_user, где определён сотрудник.</summary>
    public Clayzor.Lib.Entities.Stores.StorePreferenceSession Preferences() =>
        new(new Clayzor.Lib.Entities.Stores.StorePreferences(users, CurrentUser ?? throw new UnauthorizedAccessException(),
            async () => await RequireLoginAsync()));
    /// <summary>Сотрудник, полученный по Windows-идентичности текущей сессии.</summary>
    public Employee? CurrentUser { get; private set; }

    /// <summary>При неудачной загрузке позволяет повторить инициализацию на следующем открытии.</summary>
    public async Task<Employee> RequireAsync()
    {
        var version = _version;
        var login = await RequireLoginAsync();
        if (version != _version) throw new UnauthorizedAccessException("Контекст сотрудника изменился.");
        if (CurrentUser != null) return CurrentUser;
        _login = login;
        var task = _loading ??= Employee.GetCurrentWithRolesAsync(users, login, default);
        try
        {
            var employee = await task;
            if (version != _version) throw new UnauthorizedAccessException("Контекст сотрудника изменился.");
            await RequireLoginAsync();
            if (version != _version) throw new UnauthorizedAccessException("Контекст сотрудника изменился.");
            if (employee is not { Id: > 0 } || (_ownerId.HasValue && employee.Id != _ownerId))
            {
                Invalidate();
                throw new UnauthorizedAccessException("Не подтверждён исходный сотрудник. Повторно откройте форму.");
            }
            _ownerId = employee.Id;
            return CurrentUser = employee;
        }
        finally { if (ReferenceEquals(task, _loading)) _loading = null; }
    }
}
