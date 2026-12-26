using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using Api.Controllers;
using Api.Security;
using Core.Validation;
using Core.Entities;
using Core.Entities.EmailModels;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Text.Json;
using Core.Interfaces;
using Infrastructure.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

var checks = 0;
var metricsCalls = 0;
var pickup = Path.Combine(Path.GetTempPath(), "starwatchr-mail-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(pickup);
var settings = new EmailSettings
{
    FromEmail = "sender@example.test",
    ToEmail = "owner@example.test"
};
var sender = new PickupEmailService(Options.Create(settings), pickup);
var key = new string('x', 40);
var metricsKey = new string('m', 40);
var queries = new QueryCounter();
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["NotificationDelivery:ApiKey"] = key,
    ["Metrics:ReadKey"] = metricsKey
});
builder.Logging.ClearProviders();
builder.Services.AddSingleton<IEmailService>(sender);
builder.Services.AddDbContext<SWDbContext>(options =>
    options.UseSqlite($"Data Source={Path.Combine(pickup, "metrics-test.db")}").AddInterceptors(queries));
builder.Services.AddControllers().AddApplicationPart(typeof(NotificationMailController).Assembly);
builder.Services.AddMailProtection();
builder.Services.AddMetricsProtection();
await using var app = builder.Build();
app.UseForwardedClientAddress();
app.UseRouting();
app.UseRateLimiter();
app.MapControllers();
using (var scope = app.Services.CreateScope())
{
    var database = scope.ServiceProvider.GetRequiredService<SWDbContext>();
    await database.Database.EnsureCreatedAsync();
    var current = new PageView("recent-browser", DateOnly.FromDateTime(DateTime.UtcNow), "/moon");
    var earlier = new PageView("earlier-browser", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-120)), "/alerts?token=private#private");
    var old = new PageView("old-browser", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-200)), "/");
    database.PageViews.AddRange(current, earlier, old);
    database.Entry(earlier).Property(p => p.CreatedAt).CurrentValue = DateTime.UtcNow.AddDays(-120);
    database.Entry(old).Property(p => p.CreatedAt).CurrentValue = DateTime.UtcNow.AddDays(-200);
    await database.SaveChangesAsync();
}
await app.StartAsync();

var address = app.Services.GetRequiredService<IServer>()
    .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
using var client = new HttpClient { BaseAddress = new Uri(address) };
var message = new NotificationEmail
{
    DeliveryId = new string('a', 64),
    ToEmail = "subscriber@example.test",
    Subject = "Observing evening",
    Text = "Your observing window is 21:00 to 23:00.",
    Html = "<h1>Your observing evening</h1>",
    UnsubscribeUrl = "https://example.test/api/unsubscribe?token=test"
};

var denied = await client.PostAsJsonAsync("/internal/notification-mail", message);
Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Reject unauthenticated delivery");
var coldDenied = await client.GetAsync("/internal/notification-mail/ready");
Check(coldDenied.StatusCode == HttpStatusCode.Unauthorized, "Readiness requires the relay key");
client.DefaultRequestHeaders.Add("X-Notification-Key", key);
var ready = await client.GetAsync("/internal/notification-mail/ready");
Check(ready.StatusCode == HttpStatusCode.NoContent, "Authenticated readiness returns 204");
Check(Directory.GetFiles(pickup, "*.eml").Length == 0, "Readiness sends no email");
var accepted = await client.PostAsJsonAsync("/internal/notification-mail", message);
Check(accepted.IsSuccessStatusCode, "Authenticated delivery reaches the existing EmailService");
var notification = File.ReadAllText(Directory.GetFiles(pickup, "*.eml").Single());
Check(notification.Contains("To: subscriber@example.test"), "Notification uses subscriber address");
Check(!notification.Contains("To: owner@example.test"), "Notification does not use contact recipient");
Check(notification.Contains("text/plain") && notification.Contains("text/html"), "Plain text and HTML alternatives");
Check(notification.Contains("List-Unsubscribe-Post: List-Unsubscribe=One-Click"), "One-click unsubscribe header");
Check(notification.Contains($"<{message.DeliveryId}@example.test>"), "Stable SMTP message ID");

var before = Directory.GetFiles(pickup, "*.eml").ToHashSet();
await sender.SendEmailAsync("Contact message", "Contact body");
var contact = File.ReadAllText(Directory.GetFiles(pickup, "*.eml").Single(file => !before.Contains(file)));
Check(contact.Contains("To: owner@example.test"), "Contact mail retains configured ToEmail");
message.ToEmail = "invalid-address";
var invalid = await client.PostAsJsonAsync("/internal/notification-mail", message);
Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Invalid recipient rejected before SMTP");

// --- Metrics: read key -------------------------------------------------------------------
foreach (var path in new[] { "/metrics/pageviews", "/metrics/summary" })
{
    queries.Count = 0;
    foreach (var (authorization, name) in new[]
    {
        (null, "no key"),
        ("Bearer " + new string('w', 40), "a wrong key"),
        ("Bearer " + key, "the mail relay key"),
        ("Bearer ", "an empty key"),
        (metricsKey, "a key without the Bearer scheme")
    })
        Check(Metrics(path, authorization).StatusCode == HttpStatusCode.Unauthorized, $"{path} returns 401 for {name}");
    Check(Metrics(path + "?days=0", null).StatusCode == HttpStatusCode.Unauthorized, $"{path} checks the key before the parameters");

    foreach (var configured in new[] { null, "", new string('s', 31), new string(' ', 40) })
    {
        app.Configuration["Metrics:ReadKey"] = configured;
        Check(Metrics(path, "Bearer " + configured).StatusCode == HttpStatusCode.Unauthorized,
            $"{path} stays closed when the setting is {Printable(configured ?? "missing")}");
    }
    app.Configuration["Metrics:ReadKey"] = metricsKey;
    Check(queries.Count == 0, $"{path} runs no query for rejected calls");

    var authorized = Metrics(path, "Bearer " + metricsKey);
    Check(authorized.IsSuccessStatusCode && queries.Count == 1, $"{path} accepts the read key");
    Check(authorized.Headers.CacheControl?.NoStore == true, $"{path} is not cached");

    // --- Metrics: number of days ---
    Check(Rows(path) == 1, $"{path} defaults to 90 days");
    Check(Rows(path + "?days=181") == 2, $"{path} returns the requested number of days");
    Check(Rows(path + "?days=366") == 3, $"{path} accepts 366 days");
    foreach (var days in new[] { "0", "-1", "367", "all" })
        Check(Metrics(path + "?days=" + days, "Bearer " + metricsKey).StatusCode == HttpStatusCode.BadRequest,
            $"{path} rejects days={days}");
}
var views = await Metrics("/metrics/pageviews?days=181", "Bearer " + metricsKey).Content.ReadFromJsonAsync<JsonElement>();
Check(views[0].GetProperty("day").GetString()!.EndsWith("Z"), "Traffic timestamps explicitly use UTC");
Check(views[1].GetProperty("path").GetString() == "/alerts", "Query and fragment of existing rows are not returned");

// --- Metrics: tracking stays public, as the website calls it ------------------------------
var visitor = Guid.NewGuid().ToString();
var today = DateOnly.FromDateTime(DateTime.UtcNow);
HttpResponseMessage Track(string json, string forwardedFor = "203.0.113.50") =>
    Send(HttpMethod.Post, "/metrics/pageview", Json(json), forwardedFor, withKey: false);
string View(string userSeed, string path) => JsonSerializer.Serialize(new { userSeed, day = "2020-01-01", path });

Check(Track(View(visitor, "/solar-system")).IsSuccessStatusCode, "The website's page view is accepted without a key");
Check(Stored(visitor) is [{ Path: "/solar-system" } row] && row.Day == today, "The server sets the day");
foreach (var (sent, expected) in new[]
{
    ("/", "/"),
    ("/alerts?token=secret#top", "/alerts"),
    ("/moon#?x", "/moon"),
    ("/" + new string('a', 199), "/" + new string('a', 199)),
    ("/" + new string('a', 200), "/" + new string('a', 199)),
    ("/evening?" + new string('q', 1000), "/evening")
})
{
    var seed = Guid.NewGuid().ToString();
    Check(Track(View(seed, sent)).IsSuccessStatusCode && Stored(seed).Single().Path == expected,
        $"Path {Printable(sent)} is stored as {Printable(expected)}");
}
var stored = Rows("/metrics/pageviews");
foreach (var path in new[] { "", "moon", "?a=/", "https://example.test/", " /moon", "/a\nb" })
    Check(Track(View(visitor, path)).StatusCode == HttpStatusCode.BadRequest, $"Path rejected: {Printable(path)}");
foreach (var seed in new[] { "", "legacy-id", visitor + "0", visitor.Replace("-", ""), "{" + visitor + "}", new string('a', 36) })
    Check(Track(View(seed, "/")).StatusCode == HttpStatusCode.BadRequest, $"Visitor id rejected: {Printable(seed)}");
foreach (var json in new[] { "not json", "{}", """{"userSeed":null,"path":"/"}""", $$"""{"userSeed":"{{visitor}}","path":null}""" })
    Check(Track(json).StatusCode == HttpStatusCode.BadRequest, $"Page view rejected: {Printable(json)}");
Check(Track(View(visitor, "/" + new string('a', 5000))).StatusCode == HttpStatusCode.RequestEntityTooLarge, "Page view above 4 KB returns 413");
Check(Rows("/metrics/pageviews") == stored, "Rejected page views are not stored");

// --- Metrics: rate limits ----------------------------------------------------------------
for (var i = 0; i < MetricsProtection.PageViewsPerClientPerHour; i++)
    if (Track("{}", "198.51.100.50").StatusCode != HttpStatusCode.BadRequest)
        throw new InvalidOperationException($"Page view {i + 1} was limited too early");
Check(Track(View(visitor, "/"), "198.51.100.50").StatusCode == HttpStatusCode.TooManyRequests,
    $"Page view {MetricsProtection.PageViewsPerClientPerHour + 1} within the hour returns 429");
Check(Track(View(visitor, "/"), "198.51.100.51").IsSuccessStatusCode, "Page views from another IP are not affected");
Check(Metrics("/metrics/pageviews", "Bearer " + metricsKey, "198.51.100.50").IsSuccessStatusCode, "Reading has its own limit");
for (var i = 0; i < MetricsProtection.ReadsPerClientPerHour; i++)
    if (Metrics("/metrics/pageviews", null, "198.51.100.52").StatusCode != HttpStatusCode.Unauthorized)
        throw new InvalidOperationException($"Metrics read {i + 1} was limited too early");
var limitedRead = Metrics("/metrics/summary", "Bearer " + metricsKey, "198.51.100.52");
Check(limitedRead.StatusCode == HttpStatusCode.TooManyRequests && limitedRead.Headers.RetryAfter is not null,
    $"Metrics read {MetricsProtection.ReadsPerClientPerHour + 1} within the hour returns 429 (rejected calls count)");

// --- Recipient: exactly one bare mailbox -------------------------------------------------
string[] rejectedRecipients =
[
    "a@x.nl,b@y.nl", "a@x.nl;b@y.nl", "a@x.nl\r\nBcc: c@z.nl", "a@x.nl\nBcc: c@z.nl",
    "\"Naam\" <a@x.nl>", "<a@x.nl>", "Naam <a@x.nl>", "root@localhost", "a b@x.nl", "", "   ",
    "a@@x.nl", "a@b@x.nl", "a(comment)@x.nl", "a@[127.0.0.1]", "a\\b@x.nl", "a:b@x.nl",
    ".a@x.nl", "a.@x.nl", "a..b@x.nl", "a@.x.nl", "a@x.nl.", "a@x..nl", "a@x.nl\u202e", "a\u200b@x.nl",
    new string('a', 65) + "@x.nl", "a@" + new string('b', 250) + ".nl"
];
foreach (var recipient in rejectedRecipients)
    Check(!SingleMailbox.TryParse(recipient, out _), $"Recipient rejected: {Printable(recipient)}");
string[] acceptedRecipients = ["a@x.nl", " a@x.nl ", "first.last+tag@sub.example.co.uk", new string('a', 64) + "@x.nl"];
foreach (var recipient in acceptedRecipients)
    Check(SingleMailbox.TryParse(recipient, out var parsed) && parsed.Address == recipient.Trim(),
        $"Recipient accepted: {Printable(recipient)}");

foreach (var recipient in new[] { "a@x.nl,b@y.nl", "a@x.nl;b@y.nl", "a@x.nl\r\nBcc: c@z.nl", "\"Naam\" <a@x.nl>", "root@localhost", "a b@x.nl", "" })
{
    message.ToEmail = recipient;
    var response = await client.PostAsJsonAsync("/internal/notification-mail", message);
    Check(response.StatusCode == HttpStatusCode.BadRequest, $"Relay returns 400 for {Printable(recipient)}");
}
var missingRecipient = await client.PostAsync("/internal/notification-mail", Json("""{"deliveryId":"%ID%","subject":"s","text":"t","html":"h"}""".Replace("%ID%", new string('b', 64))));
Check(missingRecipient.StatusCode == HttpStatusCode.BadRequest, "Relay returns 400 without recipient");

// Second line of defence: the service itself refuses a list even if model validation is skipped.
message.ToEmail = "a@x.nl,b@y.nl";
var serviceRejected = false;
try { await sender.SendNotificationAsync(message); }
catch (ArgumentException) { serviceRejected = true; }
Check(serviceRejected, "EmailService refuses a recipient list right before sending");

before = Directory.GetFiles(pickup, "*.eml").ToHashSet();
message.ToEmail = " Subscriber2@example.test ";
message.DeliveryId = new string('c', 64);
var trimmed = await client.PostAsJsonAsync("/internal/notification-mail", message);
var single = File.ReadAllText(Directory.GetFiles(pickup, "*.eml").Single(file => !before.Contains(file)));
Check(trimmed.IsSuccessStatusCode && HeaderValues(single, "To").SequenceEqual(["Subscriber2@example.test"]),
    "Relay mail has exactly one recipient");

// --- Text cleaning ----------------------------------------------------------------------
Check(MailText.Subject("Hi\r\nBcc: evil@x.nl\u2028x\t\0") == "Hi  Bcc: evil@x.nl x", "Subject control/line-break characters become spaces");
Check(MailText.Body("a\r\nb\rc\td\u0007e\u001bf\u2028g") == "a\nb\nc\tdef\ng", "Body keeps only \\n and \\t");

// --- Public contact endpoint -------------------------------------------------------------
var contactPassed = 0; // contact requests that got past the rate limiter
HttpResponseMessage Contact(string json, string forwardedFor)
{
    var response = Send(HttpMethod.Post, "/Email/send", Json(json), forwardedFor);
    if (response.StatusCode != HttpStatusCode.TooManyRequests) contactPassed++;
    return response;
}

before = Directory.GetFiles(pickup, "*.eml").ToHashSet();
var injected = Contact("""{"subject":"Hi\r\nBcc: evil@x.nl","body":"Idea: more moons\r\nName: Test"}""", "203.0.113.1");
var contactMail = File.ReadAllText(Directory.GetFiles(pickup, "*.eml").Single(file => !before.Contains(file)));
Check(injected.IsSuccessStatusCode, "Valid contact request is accepted");
Check(HeaderValues(contactMail, "To").SequenceEqual(["owner@example.test"]), "Contact mail goes only to configured ToEmail");
Check(HeaderValues(contactMail, "Bcc").Length == 0 && HeaderValues(contactMail, "Cc").Length == 0, "Subject cannot inject Bcc/Cc headers");
Check(!contactMail.Contains("text/html"), "Contact mail is plain text only");

(string Json, string Name)[] badContacts =
[
    ("""{"subject":"s"}""", "missing body"),
    ("""{"body":"b"}""", "missing subject"),
    ("""{"subject":"","body":"b"}""", "empty subject"),
    ("""{"subject":"s","body":"   "}""", "blank body"),
    ($$"""{"subject":"{{new string('s', 301)}}","body":"b"}""", "subject of 301 characters"),
    ($$"""{"subject":"s","body":"{{new string('b', 10_001)}}"}""", "body of 10,001 characters"),
    ("not json", "malformed JSON"),
];
foreach (var (json, name) in badContacts)
    Check(Contact(json, "203.0.113.1").StatusCode == HttpStatusCode.BadRequest, $"Contact returns 400 for {name}");
Check(Contact($$"""{"subject":"{{new string('s', 300)}}","body":"{{new string('b', 10_000)}}"}""", "203.0.113.2").IsSuccessStatusCode,
    "Contact accepts subject 300 and body 10,000 characters");
var tooLarge = Contact($$"""{"subject":"s","body":"{{new string('b', 70_000)}}"}""", "203.0.113.3");
Check(tooLarge.StatusCode == HttpStatusCode.RequestEntityTooLarge, $"Contact returns 413 above 64 KB (got {(int)tooLarge.StatusCode})");

sender.SimulateSmtpOutage = true;
var outage = Contact("""{"subject":"s","body":"b"}""", "203.0.113.4");
var outageBody = await outage.Content.ReadAsStringAsync();
sender.SimulateSmtpOutage = false;
Check(outage.StatusCode == HttpStatusCode.BadGateway, "SMTP failure returns 502");
Check(!outageBody.Contains("owner@") && !outageBody.Contains("Exception") && !outageBody.Contains(" at "),
    "502 response has no address, exception or stack trace");

// --- Rate limiting -----------------------------------------------------------------------
const string invalidContact = """{"subject":"","body":""}""";
for (var i = 0; i < 10; i++)
    Check(Contact(invalidContact, "198.51.100.10").StatusCode == HttpStatusCode.BadRequest, $"Request {i + 1} of 10 within the hour is allowed");
var limited = Contact("""{"subject":"s","body":"b"}""", "198.51.100.10");
Check(limited.StatusCode == HttpStatusCode.TooManyRequests, "Request 11 from the same IP returns 429 (invalid requests count)");
Check(limited.Headers.RetryAfter is not null, "429 carries Retry-After");
Check(Send(HttpMethod.Get, "/Email/setalive", null, "198.51.100.10").IsSuccessStatusCode, "setalive keeps working for a limited IP");
Check(Metrics("/metrics/pageviews", "Bearer " + metricsKey, "198.51.100.10").IsSuccessStatusCode, "Other endpoints keep working for a limited IP");
Check(Send(HttpMethod.Options, "/Email/send", null, "198.51.100.10").StatusCode != HttpStatusCode.TooManyRequests, "OPTIONS is not rate limited");
Check(Contact(invalidContact, "198.51.100.11").StatusCode == HttpStatusCode.BadRequest, "Another IP is not affected");

// Only the rightmost X-Forwarded-For entry counts; earlier entries are client-supplied.
for (var i = 0; i < 10; i++) Contact(invalidContact, "192.0.2.66, 198.51.100.20");
Check(Contact(invalidContact, "192.0.2.66, 198.51.100.20").StatusCode == HttpStatusCode.TooManyRequests, "Spoofed left-hand X-Forwarded-For does not reset the limit");
Check(Contact(invalidContact, "192.0.2.66, 198.51.100.21").StatusCode == HttpStatusCode.BadRequest, "Client IP is the rightmost X-Forwarded-For entry");
for (var i = 0; i < 10; i++) Contact(invalidContact, "198.51.100.30:1111");
Check(Contact(invalidContact, "198.51.100.30:2222").StatusCode == HttpStatusCode.TooManyRequests, "App Service ip:port format is parsed per IP");
for (var i = 0; i < 10; i++) Contact(invalidContact, "2001:db8:1:2::1");
Check(Contact(invalidContact, "2001:db8:1:2::ffff").StatusCode == HttpStatusCode.TooManyRequests, "IPv6 clients are limited per /64");

// Unauthenticated relay calls are limited per IP; the worker with the relay key is not.
for (var i = 0; i < 10; i++) Send(HttpMethod.Post, "/internal/notification-mail", Json("{}"), "198.51.100.40", withKey: false);
Check(Send(HttpMethod.Post, "/internal/notification-mail", Json("{}"), "198.51.100.40", withKey: false).StatusCode == HttpStatusCode.TooManyRequests,
    "Relay without key is rate limited");
for (var i = 0; i < 12; i++) Send(HttpMethod.Post, "/internal/notification-mail", Json("{}"), "198.51.100.41");
Check(Send(HttpMethod.Post, "/internal/notification-mail", Json("{}"), "198.51.100.41").StatusCode == HttpStatusCode.BadRequest,
    "Relay with key is not rate limited");

// Daily budget across all IPs: fresh IPs (one request each) until the budget is used up.
var fresh = 0;
HttpResponseMessage last;
do last = Contact(invalidContact, $"10.1.{fresh / 250}.{fresh++ % 250}");
while (last.StatusCode != HttpStatusCode.TooManyRequests && fresh < 1000);
Check(last.StatusCode == HttpStatusCode.TooManyRequests && contactPassed == MailProtection.ContactMailsPerDay,
    $"Daily budget: request {MailProtection.ContactMailsPerDay + 1} of the day returns 429 from a fresh IP (passed {contactPassed})");

await app.StopAsync();
Console.WriteLine($"{checks} API integration checks passed; isolated database and local email capture only.");

// Without forwardedFor every call gets its own address, so that only the rate limit checks hit a limit.
HttpResponseMessage Metrics(string path, string? authorization, string? forwardedFor = null)
{
    using var request = new HttpRequestMessage(HttpMethod.Get, path);
    request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor ?? $"10.2.{metricsCalls / 250}.{metricsCalls++ % 250}");
    if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
    return client.Send(request);
}

int Rows(string path) =>
    Metrics(path, "Bearer " + metricsKey).Content.ReadFromJsonAsync<JsonElement>().Result.GetArrayLength();

PageView[] Stored(string userSeed)
{
    using var scope = app.Services.CreateScope();
    return [.. scope.ServiceProvider.GetRequiredService<SWDbContext>().PageViews.Where(p => p.UserSeed == userSeed)];
}

HttpResponseMessage Send(HttpMethod method, string path, HttpContent? content, string forwardedFor, bool withKey = true)
{
    using var request = new HttpRequestMessage(method, path) { Content = content };
    request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
    if (!withKey) request.Headers.Add("X-Notification-Key", "wrong");
    using var plain = new HttpClient { BaseAddress = client.BaseAddress };
    if (withKey) plain.DefaultRequestHeaders.Add("X-Notification-Key", key);
    return plain.Send(request);
}

static StringContent Json(string json) => new(json, System.Text.Encoding.UTF8, "application/json");

static string[] HeaderValues(string eml, string name) =>
    eml[..eml.IndexOf("\r\n\r\n", StringComparison.Ordinal)]
        .Split("\r\n")
        .Where(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))
        .Select(line => line[(name.Length + 1)..].Trim())
        .ToArray();

static string Printable(string value) =>
    JsonSerializer.Serialize(value.Length > 40 ? value[..20] + "\u2026(" + value.Length + ")" : value);

void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    checks++;
    Console.WriteLine("PASS " + description);
}

sealed class QueryCounter : DbCommandInterceptor
{
    public int Count { get; set; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Count++;
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}

sealed class PickupEmailService(IOptions<EmailSettings> settings, string directory) : EmailService(settings)
{
    /// <summary>Points the client at a closed local port, so sending fails like a real SMTP outage.</summary>
    public bool SimulateSmtpOutage { get; set; }

    protected override SmtpClient CreateClient() => SimulateSmtpOutage
        ? new SmtpClient("127.0.0.1", 1) { EnableSsl = false, Timeout = 5000 }
        : new SmtpClient
        {
            DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory,
            PickupDirectoryLocation = directory,
            EnableSsl = false
        };
}
