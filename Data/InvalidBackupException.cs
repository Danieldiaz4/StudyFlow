namespace StudyFlow.Data;

/// <summary>Motivo por el que un archivo no se acepta como copia de seguridad.</summary>
public enum InvalidBackupReason
{
    /// <summary>No existe, no es una base de datos SQLite o está dañada.</summary>
    NotSqlite,
    /// <summary>Es SQLite, pero le faltan las tablas de StudyFlow.</summary>
    NotStudyFlow,
    /// <summary>Viene de una versión de la app más nueva (<c>user_version</c> mayor que <see cref="DBManager.SchemaVersion"/>).</summary>
    NewerVersion
}

/// <summary>
/// El archivo no es una copia de seguridad que se pueda restaurar. El texto para el usuario lo decide quien la
/// captura a partir de <see cref="Reason"/>.
/// </summary>
public sealed class InvalidBackupException : Exception
{
    public InvalidBackupException(InvalidBackupReason reason, Exception? innerException = null)
        : base($"Copia de seguridad no válida: {reason}.", innerException) => Reason = reason;

    public InvalidBackupReason Reason { get; }
}
