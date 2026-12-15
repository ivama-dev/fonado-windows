using System.Net;
using System.Text.Json;
using Fonado.Windows.Accounts;

internal static class EntraPolicyChecks
{
    private const string Email = "person@example.test";
    private const string Required = """{"code":"entra_required","error":"private-service-detail"}""";
    private const string Blocked = """{"code":"entra_suspended","error":"private-service-detail"}""";

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    private static async Task<AccountException> Error(Task request)
    {
        try { await request; throw new Exception("Failed request was accepted"); }
        catch (AccountException ex)
        {
            Check(!ex.Message.Contains("private-service-detail"), "Service detail escaped");
            return ex;
        }
    }

    internal static async Task RunAsync()
    {
        var device = Guid.NewGuid().ToString();
        DeviceSession Grant() => new()
        {
            UserId = "person", Email = Email, Token = new string('a', 43), RefreshToken = new string('b', 43),
            DeviceId = device, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(),
            DeviceExpiresAt = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
        };
        var store = new MemorySessionStore(null);
        var h = new QueueHandler();
        using var c = new AccountClient(h, store, device);
        var launches = 0;
        Task Switch(CancellationToken ct) { ct.ThrowIfCancellationRequested(); launches++; return Task.CompletedTask; }
        foreach (var path in new[] { "account/code", "account/verify", "account/device/verify", "account/password", "account/me", "cloud/me" })
        {
            if (path.EndsWith("/me")) h.Add("account/verify", """{"token":"temporary"}""");
            h.Add(path, Required, status: HttpStatusCode.Forbidden);
            var before = launches;
            await c.RunEmailSignInAsync(async ct =>
            {
                switch (path)
                {
                    case "account/code": await c.SendCodeAsync(Email, ct); break;
                    case "account/password": await c.PasswordAsync(Email, "test-only", ct); break;
                    case "account/device/verify": await c.VerifyDeviceAsync("test","123456",ct); break;
                    default:
                        await c.VerifyAsync("test", "123456", ct);
                        if (path == "account/me") await c.GetAccountAsync(ct);
                        if (path == "cloud/me") await c.GetMembershipsAsync(ct);
                        break;
                }
            }, Switch, default);
            Check(launches == before + 1 && !c.SignedIn && store.Value is null, "Explicit email attempt did not switch exactly once");
        }
        foreach (var (body, status) in new[] {
            (Required,HttpStatusCode.BadRequest), (Required,HttpStatusCode.ServiceUnavailable),
            ("{}",HttpStatusCode.Forbidden), (Blocked,HttpStatusCode.Forbidden),
            ("""{"code":"other","code":"entra_required"}""",HttpStatusCode.Forbidden),
            (Required + new string(' ',4100),HttpStatusCode.Forbidden)
        })
        {
            h.Add("account/code",body,status:status);
            var before = launches;
            var failure = await Error(c.RunEmailSignInAsync(ct=>c.SendCodeAsync(Email,ct),Switch,default));
            Check(launches == before && !failure.SessionExpired, "Unexpected automatic redirect or sign-out");
            if (body == Blocked) Check(failure.Message.Contains("gesperrt"),"Suspension needs a clear hint");
        }

        // Retiring one company is not evidence that the account is invalid for all others.
        store.Save(Grant()); Check(c.Restore(), "Restore failed");
        var membership = new Membership { Id="first", Name="First", Extension="101", Trial=new Trial() };
        foreach (var body in new[] { Required, Blocked })
        {
            h.Add("cloud/device-configuration",body,status:HttpStatusCode.Forbidden);
            var failure = await Error(c.ProvisionAsync(membership,device,default));
            Check(!failure.SessionExpired && c.CanRenew && c.SignedIn && store.Value != null, "Company-only denial revoked a valid grant");
            h.Add("cloud/microsoft365/status",body,status:HttpStatusCode.Forbidden);
            var outlook = await Error(c.GetMicrosoftCompanyAsync(membership.Id, default));
            Check(!outlook.SessionExpired && c.CanRenew && c.SignedIn && store.Value != null && c.EndedSessionMessage is null,
                "Outlook company denial revoked the separate Fonado grant");
        }
        h.Add("account/me","{}",status:HttpStatusCode.Forbidden);
        Check(!(await Error(c.GetAccountAsync(default))).SessionExpired && c.SignedIn, "Generic denial revoked a session");

        // A transport failure during rotation must preserve the same retry identity.
        var requestId = "";
        h.Add("account/me","{}",status:HttpStatusCode.Unauthorized);
        h.Add("account/device/refresh","{}",request =>
        {
            using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            requestId = json.RootElement.GetProperty("request_id").GetString()!;
            throw new HttpRequestException("offline");
        });
        try { await c.GetAccountAsync(default); throw new Exception("Offline request succeeded"); }
        catch (HttpRequestException) { }
        Check(c.SignedIn && Guid.TryParse(requestId,out _) && store.Value?.PendingRequestId == requestId, "Lost rotation after transport error");
        var next = Grant();
        next.Token = new string('x',43); next.RefreshToken = new string('y',43);
        h.Add("account/me","{}",status:HttpStatusCode.Unauthorized);
        h.Add("account/device/refresh",JsonSerializer.Serialize(next,new JsonSerializerOptions {PropertyNamingPolicy=JsonNamingPolicy.SnakeCaseLower}),request =>
        {
            using var json = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Check(json.RootElement.GetProperty("request_id").GetString()==requestId, "Rotation retry changed identity");
        });
        h.Add("account/me","""{"id":"person","email":"person@example.test","auth_method":"entra"}""",
            request=>Check(request.Headers.Authorization?.Parameter==next.Token,"Retried with stale bearer"));
        Check((await c.GetAccountAsync(default)).AuthMethod=="entra" && store.Value?.RefreshToken==next.RefreshToken &&
              store.Value.PendingRequestId is null,"Refreshed session lost identity or pending state");

        foreach (var path in new[] { "account/me", "cloud/me", "account/device/refresh" })
        foreach (var body in new[] { Required, Blocked })
        {
            if (!c.SignedIn) { store.Save(Grant()); c.Restore(); }
            if (path=="account/device/refresh") h.Add("account/me","{}",status:HttpStatusCode.Unauthorized);
            h.Add(path,body,status:HttpStatusCode.Forbidden);
            var failure = await Error(path=="cloud/me" ? c.GetMembershipsAsync(default) : c.GetAccountAsync(default));
            Check(failure.SessionExpired && !c.SignedIn && store.Value is null &&
                c.EndedSessionMessage!.Contains(body==Blocked ? "gesperrt" : "Microsoft"),"Missing terminal sign-out or hint");
        }
        // A 403 from device renewal is a session error even if the request that
        // triggered it was only checking optional Outlook access.
        store.Save(Grant());
        Check(c.Restore() && c.EndedSessionMessage is null, "New login retained an old suspension message");
        h.Add("cloud/microsoft365/status","{}",status:HttpStatusCode.Unauthorized);
        h.Add("account/device/refresh",Blocked,status:HttpStatusCode.Forbidden);
        var revoked = await Error(c.GetMicrosoftCompanyAsync(membership.Id, default));
        Check(revoked is { SessionExpired: true, StatusCode: 403, ServiceCode: "entra_suspended" } &&
              !c.SignedIn && store.Value is null && c.EndedSessionMessage == AccountException.SuspendedMessage,
              "Outlook status refresh masked a revoked Fonado session");
        Check(h.Remaining==0 && launches==6, "Background request launched interactive authentication");
        Console.WriteLine("PASS: explicit Microsoft handoff, scoped denial, session-only suspension, offline rotation retry and persisted renewal.");
    }
}
