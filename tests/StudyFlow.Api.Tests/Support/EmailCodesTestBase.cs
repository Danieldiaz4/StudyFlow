using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudyFlow.Api.Data;
using StudyFlow.Api.Services;

namespace StudyFlow.Api.Tests;

/// <summary>
/// Base de los tests de recuperación de la contraseña y confirmación del correo: llamadas a los endpoints, lectura de
/// los correos capturados (<see cref="ApiFactory.Emails"/>) y de la tabla <c>EmailCodes</c>.
/// </summary>
public abstract class EmailCodesTestBase : ApiTestBase
{
    protected const string PasswordResetPath = "/api/v1/auth/password-reset";
    protected const string PasswordResetConfirmPath = "/api/v1/auth/password-reset/confirm";
    protected const string EmailConfirmationPath = "/api/v1/me/email-confirmation";
    protected const string EmailConfirmationConfirmPath = "/api/v1/me/email-confirmation/confirm";
    protected const string NewPassword = "contrasena-nueva-de-prueba-2";

    protected const string ResetSubject = EmailTemplates.PasswordResetSubject;
    protected const string ConfirmationSubject = EmailTemplates.EmailConfirmationSubject;

    protected EmailCodesTestBase()
    {
    }

    protected EmailCodesTestBase(ApiFactory factory)
        : base(factory)
    {
    }

    protected CapturingEmailOutbox Emails => Factory.Emails;

    protected Task<HttpResponseMessage> RequestResetAsync(string? email) =>
        PostAsync(PasswordResetPath, new { email });

    protected Task<HttpResponseMessage> ConfirmResetAsync(string? email, string? code, string? newPassword = NewPassword) =>
        PostAsync(PasswordResetConfirmPath, new { email, code, newPassword });

    protected Task<HttpResponseMessage> RequestConfirmationAsync(string accessToken) =>
        SendAsync(HttpMethod.Post, EmailConfirmationPath, accessToken);

    protected Task<HttpResponseMessage> ConfirmEmailAsync(string accessToken, string? code) =>
        SendAsync(HttpMethod.Post, EmailConfirmationConfirmPath, accessToken, new { code });

    protected string LastResetCode(string email) => Emails.LastCode(email, ResetSubject);

    protected string LastConfirmationCode(string email) => Emails.LastCode(email, ConfirmationSubject);

    protected int CountEmails(string email, string subject) => Emails.To(email).Count(m => m.Subject == subject);

    /// <summary>Un código de 6 dígitos distinto del indicado.</summary>
    protected static string OtherCode(string code) =>
        ((int.Parse(code, CultureInfo.InvariantCulture) + 1) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    protected async Task<List<EmailCode>> CodesOfAsync(Guid accountId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.EmailCodes.AsNoTracking().Where(c => c.UserId == accountId).ToListAsync().ConfigureAwait(false);
    }
}
