namespace Fonado.Windows.Accounts;

// Account and provisioning HTTP requests use this single service origin.
// SIP identities and media servers remain supplied by validated provisioning.
internal static class ServiceEndpoints
{
    public static readonly Uri ApiBaseUri = new("https://api.fonado.ai/v1/");
}
