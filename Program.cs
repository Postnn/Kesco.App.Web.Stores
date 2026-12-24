using Clayzor.Lib.Web.Controls.Components.Presence;
using Microsoft.AspNetCore.DataProtection;
using Clayzor.Lib.DALC;
using Clayzor.Lib.Entities.MedicalTests;
using Clayzor.Lib.Web.Controls;
using Clayzor.Lib.Web.Controls.Services;
using Clayzor.Lib.Web.Controls.Themes;
using Clayzor.Lib.Web.Settings;
using Kesco.App.Web.Stores.Components;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor.Extensions;
using MudBlazor.Extensions.Options;
using MudBlazor.Services;

var configDirectory = Environment.GetEnvironmentVariable("CLAYZOR_CONFIG");
ClayCorporateCulture.Apply(configDirectory);

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddClayDeployment(builder.Environment.ContentRootPath, configDirectory)
    .AddEnvironmentVariables();
builder.Configuration.RequireConnection("DS_user");
builder.Configuration.RequireConnection("DS_person");
var claySettings = builder.Configuration.BindClaySettings();
builder.Services.AddSingleton(claySettings);
DapperColumnMapper.Initialize();

builder.Services.AddScoped<ClayErrorService>();
builder.Services.AddScoped<ISqlErrorHandler>(sp => sp.GetRequiredService<ClayErrorService>());
builder.Services.AddScoped<DbManager>(sp => new DbManager(builder.Configuration.RequireConnection("DS_person"),
    sp.GetRequiredService<ISqlErrorHandler>(), impersonationIdentityResolver: () => ClaySqlWindowsIdentity.ResolveAsync(sp)));
DbManager NamedDatabase(IServiceProvider scope, string name) =>
    new(builder.Configuration.RequireConnection(name), scope.GetRequiredService<ISqlErrorHandler>(),
        impersonationIdentityResolver: () => ClaySqlWindowsIdentity.ResolveAsync(scope));
builder.Services.AddKeyedScoped<DbManager>("DS_user", (scope, _) => NamedDatabase(scope, "DS_user"));
builder.Services.AddKeyedScoped<DbManager>("DS_person", (scope, _) => scope.GetRequiredService<DbManager>());
if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("DS_doc")))
    builder.Services.AddKeyedScoped<DbManager>("DS_doc", (scope, _) => NamedDatabase(scope, "DS_doc"));
builder.Services.AddScoped<Kesco.App.Web.Stores.Services.StoreUserContext>();
builder.Services.AddClayEntityPresence();
builder.Services.AddScoped<ClayDbReconnectService>();
builder.Services.AddScoped<ClayFormWindowService>();
builder.Services.AddTransient<Kesco.App.Web.Stores.Services.StoreDelivery>();
builder.Services.AddScoped<ClaySelectAdvancedSearchService>();
builder.Services.AddSingleton<ClayDialogRegistry>();
builder.Services.AddClayTree(builder.Configuration);
builder.Services.AddScoped<Clayzor.Lib.Web.Controls.Components.Tree.State.ClayTreeMemoryStateStore>();
var draftSettings = builder.Configuration.BindClayDraftSettings();
builder.Services.AddSingleton(draftSettings);
builder.Services.AddScoped<ClayDraftService>();

builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
builder.Services.AddAuthorization(options => options.FallbackPolicy = options.DefaultPolicy);
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddInventoryThemePreferences(async sp =>
    (await sp.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync()).User,
    sp => new ClayAppSettings { ConnectionString = sp.GetRequiredService<IConfiguration>().RequireConnection("DS_user") });

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddMudServices();
builder.Services.AddMudExtensions(cfg => cfg.WithDefaultDialogOptions(d =>
{
    d.DragMode = MudDialogDragMode.Simple;
    d.Animations = [];
    d.AnimateClose = false;
}));
builder.Services.AddHttpContextAccessor();

if (builder.Configuration["ClayKeys:Directory"] is { Length: > 0 } keys)
{
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keys))
        .SetApplicationName("Kesco.App.Web.Stores");
}

var app = builder.Build();
if (builder.Configuration["PathBase"] is { Length: > 0 } pathBase)
    app.UsePathBase(pathBase);
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseClayStaticFiles();
app.UseAntiforgery();
app.UseAuthentication();
app.UseAuthorization();
if (draftSettings.Enabled)
    DraftKeyEndpoint.Map(app);
app.MapClayDialogResult();
// Точный маршрут SOAP зарезервирован до реализации S19–S20.
app.MapMethods("/srv.asmx", ["GET", "POST"], () => Results.StatusCode(StatusCodes.Status501NotImplemented));
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
