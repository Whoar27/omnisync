using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;
using OmniSync.Infrastructure.Execution;

namespace OmniSync.Infrastructure.Auth;

/// <summary>
/// Sesión de una cuenta personal de Microsoft. La contraseña se escribe en el navegador del sistema;
/// la aplicación solo guarda el token, cifrado para este usuario de Windows.
/// </summary>
public sealed class MicrosoftAccount
{
    private static readonly string[] Scopes = ["User.Read", "Files.ReadWrite"];

    private readonly IPublicClientApplication _app;

    private MicrosoftAccount(IPublicClientApplication app) => _app = app;

    public static async Task<MicrosoftAccount> CreateAsync(string clientId, string redirectUri, string dataFolder)
    {
        var app = PublicClientApplicationBuilder
            .Create(clientId)
            .WithAuthority("https://login.microsoftonline.com/consumers")
            .WithRedirectUri(redirectUri)
            .Build();

        var cache = await MsalCacheHelper.CreateAsync(new StorageCreationPropertiesBuilder("tokens.bin", dataFolder).Build());
        cache.RegisterCache(app.UserTokenCache);
        return new MicrosoftAccount(app);
    }

    /// <summary>Null si no hay sesión guardada.</summary>
    public async Task<string?> GetNameAsync() => (await _app.GetAccountsAsync()).FirstOrDefault()?.Username;

    public async Task<string> SignInAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _app.AcquireTokenInteractive(Scopes)
                .WithUseEmbeddedWebView(false)
                .WithPrompt(Prompt.SelectAccount)
                .ExecuteAsync(cancellationToken);
            return result.Account.Username;
        }
        catch (MsalException error)
        {
            throw new CloudException("No se pudo iniciar sesión.", error);
        }
    }

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        try
        {
            var account = (await _app.GetAccountsAsync()).FirstOrDefault();
            return (await _app.AcquireTokenSilent(Scopes, account).ExecuteAsync(cancellationToken)).AccessToken;
        }
        catch (MsalUiRequiredException error)
        {
            throw new CloudException("Hay que volver a iniciar sesión.", error);
        }
        catch (Exception error) when (error is MsalException or HttpRequestException)
        {
            throw new CloudException("No se pudo conectar con Microsoft.", error);
        }
    }

    public async Task SignOutAsync()
    {
        foreach (var account in await _app.GetAccountsAsync())
        {
            await _app.RemoveAsync(account);
        }
    }
}
