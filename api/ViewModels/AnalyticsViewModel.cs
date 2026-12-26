namespace Api.ViewModels
{
    public class PageViewModel
    {
        public const int MaxRequestBytes = 4 * 1024;

        public string UserSeed { get; set; } = "";

        /// <summary>Still accepted because the website sends it; the server stores its own UTC date.</summary>
        public DateOnly Day { get; set; }

        public string Path { get; set; } = "";
    }

    public record PageViewDto(
        string UserSeed,
        DateTime Day,
        string Path
    );

    public record AnalyticsSummaryDto(
        DateOnly Day,
        int PageViews,
        int UniqueVisitors
    );
}
