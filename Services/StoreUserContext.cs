using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.Inventory;
using Microsoft.AspNetCore.Components.Authorization;

namespace Kesco.App.Web.Stores.Services;

/// <summary>Текущий сотрудник определяется один раз на интерактивную сессию через DS_user.</summary>
public sealed class StoreUserContext(AuthenticationStateProvider auth, [FromKeyedServices("DS_user")] DbManager users)
{
    private Task<Employee?>? _loading;
    private int? _ownerId;

    /// <summary>После отказа текущая сессия может восстановить только первоначального сотрудника.</summary>
    internal void Invalidate() => CurrentUser = null;

    /// <summary>Настройки окна на том же DS_user, где определён сотрудник.</summary>
    public Clayzor.Lib.Entities.Stores.StorePreferenceSession Preferences() =>
        new(new Clayzor.Lib.Entities.Stores.StorePreferences(users, CurrentUser ?? throw new UnauthorizedAccessException(),
            async () => (await auth.GetAuthenticationStateAsync()).User.Identity is { IsAuthenticated: true } identity
                ? identity.Name : null));
    /// <summary>Сотрудник, полученный по Windows-идентичности текущей сессии.</summary>
    public Employee? CurrentUser { get; private set; }

    /// <summary>При неудачной загрузке позволяет повторить инициализацию на следующем открытии.</summary>
    public async Task<Employee> RequireAsync()
    {
        if (CurrentUser != null) return CurrentUser;
        var task = _loading ??= LoadAsync();
        try
        {
            var employee = await task;
            if (employee is not { Id: > 0 }) throw new UnauthorizedAccessException("Не определён текущий сотрудник.");
            if (_ownerId.HasValue && employee.Id != _ownerId)
                throw new UnauthorizedAccessException("Изменился сотрудник. Откройте новую сессию.");
            _ownerId = employee.Id;
            return CurrentUser = employee;
        }
        finally { if (ReferenceEquals(task, _loading)) _loading = null; }
    }

    private async Task<Employee?> LoadAsync()
    {
        var login = (await auth.GetAuthenticationStateAsync()).User.Identity?.Name;
        return string.IsNullOrWhiteSpace(login) ? null : await Employee.GetCurrentWithRolesAsync(users, login, default);
    }
}
