#:property PublishAot=false
#:package SafeSign.Providers

using Refit;
using SafeSign.Providers;
using SafeSign.Providers.Certum;
using SafeSign.Providers.Shared;

// SafeSign's "username" alias would match the Windows USERNAME variable before the
// Certum account, so only CERTUM_* variables are visible to the provider.
var settings = new ProviderSettings([], static name =>
    name.StartsWith("CERTUM_", StringComparison.OrdinalIgnoreCase) ? Environment.GetEnvironmentVariable(name) : null);
try
{
    var token = await CertumRequests.AcquireTokenAsync(new RefitSettings(), CertumOptions.FromSettings(settings), TimeProvider.System, CancellationToken.None);
    Console.WriteLine(token.Value);
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Certum SimplySign login failed: {exception.Message}");
    return 1;
}
