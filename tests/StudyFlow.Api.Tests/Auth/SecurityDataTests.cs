using System.Text;
using Microsoft.Data.Sqlite;

namespace StudyFlow.Api.Tests;

public sealed class SecurityDataTests : ApiTestBase
{
    [Fact]
    public async Task Database_NeverContainsPlainTokensOrPassword()
    {
        var email = NewEmail();
        var registered = await RegisterAsync(email);
        var loggedIn = await LoginAsync(email);
        var rotated = await RefreshSuccessAsync(loggedIn.RefreshToken);

        var secrets = new[]
        {
            Password,
            registered.AccessToken,
            registered.RefreshToken,
            loggedIn.RefreshToken,
            rotated.RefreshToken
        };

        await using var connection = new SqliteConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        var tables = await ReadTableNamesAsync(connection);
        Assert.NotEmpty(tables);

        foreach (var table in tables)
        {
            await AssertNoSecretInTableAsync(connection, table, secrets);
        }
    }

    private static async Task<List<string>> ReadTableNamesAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static async Task AssertNoSecretInTableAsync(SqliteConnection connection, string table, string[] secrets)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM \"{table}\"";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            for (var column = 0; column < reader.FieldCount; column++)
            {
                var value = reader.GetValue(column);
                foreach (var secret in secrets)
                {
                    var leaked = value switch
                    {
                        string text => text.Contains(secret, StringComparison.Ordinal),
                        byte[] bytes => bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)) >= 0,
                        _ => false
                    };
                    Assert.False(leaked, $"El secreto aparece en claro en {table}.{reader.GetName(column)}.");
                }
            }
        }
    }
}
