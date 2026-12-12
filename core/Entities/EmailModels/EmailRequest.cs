using System.ComponentModel.DataAnnotations;

namespace Core.Entities.EmailModels
{
    /// <summary>Public contact form. The recipient is always EmailSettings.ToEmail, never part of the request.</summary>
    public class EmailRequest
    {
        public const int MaxSubjectLength = 300;
        public const int MaxBodyLength = 10_000;
        public const int MaxRequestBytes = 64 * 1024;

        [Required, StringLength(MaxSubjectLength)]
        public string Subject { get; set; } = string.Empty;

        [Required, StringLength(MaxBodyLength)]
        public string Body { get; set; } = string.Empty;
    }
}
