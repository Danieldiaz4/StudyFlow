using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;

namespace StudyFlow.Api.Data;

/// <summary>
/// Clasifica errores de restricciones de SQL Server y SQLite (recorre las excepciones internas:
/// <c>SaveChanges</c> las envuelve en <c>DbUpdateException</c>; <c>ExecuteUpdate</c>/<c>ExecuteDelete</c> no).
/// </summary>
internal static class DbErrors
{
    // SQL Server: 2601 índice único duplicado, 2627 PK/UNIQUE duplicada, 547 conflicto de FK/CHECK.
    // SQLite: código 19 (constraint); ampliados 2067 UNIQUE, 1555 PRIMARY KEY, 787 FOREIGN KEY.
    private const int SqliteConstraint = 19;
    private const int SqliteConstraintUnique = 2067;
    private const int SqliteConstraintPrimaryKey = 1555;
    private const int SqliteConstraintForeignKey = 787;

    public static bool IsUniqueViolation(Exception exception) =>
        Find(exception, static e => e switch
        {
            SqlException sql => sql.Number is 2601 or 2627,
            SqliteException sqlite => sqlite.SqliteErrorCode == SqliteConstraint
                && sqlite.SqliteExtendedErrorCode is SqliteConstraintUnique or SqliteConstraintPrimaryKey,
            _ => false
        });

    public static bool IsForeignKeyViolation(Exception exception) =>
        Find(exception, static e => e switch
        {
            SqlException sql => sql.Number == 547,
            SqliteException sqlite => sqlite.SqliteErrorCode == SqliteConstraint
                && sqlite.SqliteExtendedErrorCode == SqliteConstraintForeignKey,
            _ => false
        });

    private static bool Find(Exception exception, Func<Exception, bool> predicate)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (predicate(current))
            {
                return true;
            }
        }

        return false;
    }
}
