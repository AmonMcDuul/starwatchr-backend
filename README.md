# starwatchr

## Website metrics

`POST /metrics/pageview` is public: the website records a page view with it. Reading metrics needs a key.

Set `Metrics__ReadKey` (at least 32 random characters) in the App Service application settings, or `Metrics:ReadKey` in local .NET configuration. Keep it out of source control. Do not reuse `NotificationDelivery__ApiKey` or `NOTIFICATIONS_ADMIN_KEY`; it may have the same value as the Function App's `NOTIFICATIONS_ANALYTICS_KEY`, so that the SW-Analytics dashboard needs one key. Without this setting every read returns 401.

```powershell
node -e "console.log(require('node:crypto').randomBytes(32).toString('hex'))"
```

`GET /metrics/pageviews` and `GET /metrics/summary` expect `Authorization: Bearer <key>` and take `days` (1-366, default 90).

Limits per client address per hour: 30 reads (rejected ones included) and 300 page views. They live in memory and reset on restart.

Deploy the SW-Analytics dashboard before this API: an older dashboard sends no key and gets 401.

## Checks

```powershell
dotnet run --project tests/MailServiceChecks/MailServiceChecks.csproj
```
