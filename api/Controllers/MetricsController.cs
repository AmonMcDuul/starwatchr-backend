using System.ComponentModel.DataAnnotations;
using Api.Security;
using Api.ViewModels;
using Core.Entities;
using Core.Validation;
using Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class MetricsController : ControllerBase
    {
        private const int DefaultDays = 90;
        private const int MaxDays = 366;

        private readonly SWDbContext _context;

        public MetricsController(SWDbContext context)
        {
            _context = context;
        }

        [HttpGet("pageviews")]
        [RequireMetricsReadKey]
        [EnableRateLimiting(MetricsProtection.ReadPolicy)]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IEnumerable<PageViewDto>> GetPageViews(
            [FromQuery, Range(1, MaxDays)] int days = DefaultDays)
        {
            var since = DateTime.UtcNow.AddDays(-days);
            var views = await _context.PageViews
                .AsNoTracking()
                .Where(p => p.CreatedAt >= since)
                .OrderByDescending(p => p.CreatedAt)
                .Select(p => new PageViewDto(
                    p.UserSeed,
                    DateTime.SpecifyKind(p.CreatedAt, DateTimeKind.Utc),
                    p.Path
                ))
                .ToListAsync();

            // Rows from before Track cleaned the path can still hold a query string.
            return views.Select(view => view with { Path = PagePath.WithoutQuery(view.Path) });
        }

        [HttpGet("summary")]
        [RequireMetricsReadKey]
        [EnableRateLimiting(MetricsProtection.ReadPolicy)]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IEnumerable<AnalyticsSummaryDto>> GetSummary(
            [FromQuery, Range(1, MaxDays)] int days = DefaultDays)
        {
            var since = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-days));
            return await _context.PageViews
                .Where(p => p.Day >= since)
                .GroupBy(p => p.Day)
                .OrderByDescending(g => g.Key)
                .Select(g => new AnalyticsSummaryDto(
                    g.Key,
                    g.Count(),
                    g.Select(x => x.UserSeed).Distinct().Count()
                ))
                .ToListAsync();
        }

        [HttpPost("pageview")]
        [EnableRateLimiting(MetricsProtection.TrackPolicy)]
        [RequestSizeLimit(PageViewModel.MaxRequestBytes)]
        public async Task<IActionResult> Track(PageViewModel model)
        {
            // The website identifies a browser by crypto.randomUUID().
            if (!Guid.TryParseExact(model.UserSeed, "D", out var userSeed) ||
                !PagePath.TryClean(model.Path, out var path))
                return BadRequest();

            PageView newPageView = new(userSeed.ToString(), DateOnly.FromDateTime(DateTime.UtcNow), path);
            await _context.PageViews.AddAsync(newPageView);
            await _context.SaveChangesAsync();
            return Ok();
        }
    }
}
