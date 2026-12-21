using Microsoft.Extensions.Options;
using StudyFlow.Api.Endpoints;
using StudyFlow.Api.Infrastructure;
using StudyFlow.Api.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddStudyFlowApi(builder.Configuration);

var app = builder.Build();

// Primero: IP y esquema reales del cliente (si hay proxy de confianza) para HTTPS y el límite por IP.
app.UseStudyFlowForwardedHeaders();
app.ReportEmailConfiguration();

// Errores no controlados → ProblemDetails 500 sin trazas (también en Development).
app.UseExceptionHandler();
app.UseStatusCodePages();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();
// Tras la autorización: las políticas por cuenta leen el claim "sub" y una petición sin token válido
// recibe 401 sin gastar cupo. Las políticas por IP (/auth/*, anónimas) no dependen de este orden.
app.UseRateLimiter();

app.MapHealthChecks("/health");

var api = app.MapGroup("/api/v1");
api.MapAuthEndpoints();
api.MapMeEndpoints();
api.MapInvitationEndpoints();
api.MapFriendEndpoints();
api.MapSafetyEndpoints();
api.MapSharingEndpoints();
api.MapChallengeEndpoints();
api.MapRoomEndpoints();

// Valida la configuración de tokens antes de tocar la base de datos (falla con un mensaje claro).
_ = app.Services.GetRequiredService<IOptions<JwtOptions>>().Value;
_ = app.Services.GetRequiredService<IOptions<RefreshTokenOptions>>().Value;

await app.MigrateDatabaseIfConfiguredAsync().ConfigureAwait(false);

await app.RunAsync().ConfigureAwait(false);

/// <summary>Punto de entrada; público para <c>WebApplicationFactory&lt;Program&gt;</c> en los tests.</summary>
public partial class Program;
