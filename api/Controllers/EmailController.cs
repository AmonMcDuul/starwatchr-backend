using System.Net.Mail;
using Api.Security;
using Core.Entities.EmailModels;
using Core.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class EmailController : ControllerBase
    {
        private readonly IEmailService _emailService;
        private readonly ILogger<EmailController> _logger;

        public EmailController(IEmailService emailService, ILogger<EmailController> logger)
        {
            _emailService = emailService;
            _logger = logger;
        }

        [HttpGet("setalive")]
        public IActionResult SetAlive()
        {
            return Ok();
        }

        [HttpPost("send")]
        [MailEndpoint(MailEndpointKind.PublicContact)]
        [RequestSizeLimit(EmailRequest.MaxRequestBytes)]
        public async Task<IActionResult> SendEmail([FromBody] EmailRequest request)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                await _emailService.SendEmailAsync(request.Subject, request.Body, timeout.Token);
                return Ok();
            }
            catch (Exception ex)
            {
                // Log only the failure type: exception messages can contain addresses.
                _logger.LogWarning("Contact mail delivery failed: {Failure}",
                    ex is SmtpException smtp ? $"SMTP {smtp.StatusCode}" : ex.GetType().Name);
                return StatusCode(StatusCodes.Status502BadGateway,
                    new { error = "The message could not be sent. Please try again later." });
            }
        }
    }
}
