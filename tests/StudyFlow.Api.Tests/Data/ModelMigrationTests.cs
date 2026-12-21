using Microsoft.EntityFrameworkCore;
using StudyFlow.Api.Data;

namespace StudyFlow.Api.Tests;

/// <summary>
/// El modelo EF de SQL Server debe coincidir con la última migración: si cambia sin migración, falla aquí.
/// No se conecta a ninguna base; la cadena es ficticia.
/// </summary>
public sealed class ModelMigrationTests
{
    [Fact]
    public void SqlServerModel_MatchesMigrations_NoPendingModelChanges()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=no-conectar.invalid;Database=StudyFlowModelCheck;Connection Timeout=1")
            .Options;
        using var context = new AppDbContext(options);

        Assert.False(
            context.Database.HasPendingModelChanges(),
            "El modelo EF tiene cambios sin migración: añade una migración para SQL Server.");
    }
}
