namespace StudyFlow.Api.Services;

/// <summary>Textos de los correos (español, texto plano).</summary>
internal static class EmailTemplates
{
    public const string PasswordResetSubject = "Tu código para cambiar la contraseña de StudyFlow";
    public const string EmailConfirmationSubject = "Confirma tu correo en StudyFlow";

    public static EmailMessage PasswordReset(string to, string code) => new(
        to,
        PasswordResetSubject,
        $"""
        Hola:

        Tu código para cambiar la contraseña de StudyFlow es:

        {code}

        Escríbelo en la app junto con tu contraseña nueva. El código caduca en {EmailCodes.LifetimeMinutes} minutos.

        Si no lo has pedido tú, ignora este correo: tu contraseña no cambia.

        StudyFlow
        """);

    public static EmailMessage EmailConfirmation(string to, string code) => new(
        to,
        EmailConfirmationSubject,
        $"""
        Hola:

        Tu código para confirmar tu correo en StudyFlow es:

        {code}

        Escríbelo en la pantalla «Cuenta» de la app. El código caduca en {EmailCodes.LifetimeMinutes} minutos.

        Si no has creado una cuenta en StudyFlow, ignora este correo.

        StudyFlow
        """);
}
