-- Da acceso a la base "studyflow" a la identidad administrada de la Web App, sin contraseña.
-- Ejecútalo UNA vez sobre la base "studyflow" (no sobre "master") con tu cuenta de Entra ID
-- (portal de Azure → base de datos → Query editor → "Continue as ...").
-- Sustituye studyflow-api-XXXXXXXX por el nombre real de la Web App (salida "appName" del despliegue).
--
-- Solo lectura y escritura de datos: las migraciones (cambios de esquema) se aplican con tu cuenta de administración.

CREATE USER [studyflow-api-XXXXXXXX] FROM EXTERNAL PROVIDER;
ALTER ROLE db_datareader ADD MEMBER [studyflow-api-XXXXXXXX];
ALTER ROLE db_datawriter ADD MEMBER [studyflow-api-XXXXXXXX];
