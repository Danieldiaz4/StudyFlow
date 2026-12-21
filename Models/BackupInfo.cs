namespace StudyFlow.Models;

/// <summary>Resumen de una copia de seguridad válida de StudyFlow (<c>DBManager.InspectBackupAsync</c>).</summary>
/// <param name="SchemaVersion"><c>PRAGMA user_version</c> de la copia (0 = anterior al versionado).</param>
public sealed record BackupInfo(int SchemaVersion, int TopicCount, int GoalCount, int SessionCount);
