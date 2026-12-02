using System;
using System.IO;

namespace BarRestPOS.Utils;

public static class BackupHelper
{
    public static void CrearRespaldo(string tipoEvento)
    {
        try
        {
            string appDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BarRestPOS");
            string dbFile = Path.Combine(appDataFolder, "barrestpos.db");
            
            if (!File.Exists(dbFile))
            {
                dbFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "barrestpos.db");
                if (!File.Exists(dbFile))
                {
                    dbFile = "barrestpos.db";
                    if (!File.Exists(dbFile))
                    {
                        return;
                    }
                }
            }

            // Crear carpeta destino en CommonApplicationData para los respaldos
            string targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BarResPos_Backups");
            if (!Directory.Exists(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            // Generar nombre de archivo único con fecha, hora y el tipo de evento (inicio/cierre)
            string timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string backupFileName = $"respaldo_{timestamp}_{tipoEvento}.db";
            string targetPath = Path.Combine(targetDir, backupFileName);

            // Usar la API oficial Online Backup de SQLite para incluir de forma consistente todos los datos de WAL
            bool backedUpOnline = false;
            try
            {
                using var sourceConn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbFile};Mode=ReadOnly;Default Timeout=5;");
                using var destConn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={targetPath};Mode=ReadWriteCreate;Pooling=False;");
                sourceConn.Open();
                destConn.Open();
                sourceConn.BackupDatabase(destConn);
                backedUpOnline = true;
            }
            catch
            {
                // Fallback a copia directa tras checkpoint pasivo si el backup online falla
            }

            if (!backedUpOnline)
            {
                try
                {
                    using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbFile};Mode=ReadWriteCreate;Default Timeout=5;");
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
                    cmd.ExecuteNonQuery();
                }
                catch { }

                File.Copy(dbFile, targetPath, true);
            }

            // Retención automática: conservar los últimos 30 respaldos para evitar llenar el disco en 6–12 meses
            try
            {
                var archivos = new DirectoryInfo(targetDir)
                    .GetFiles("respaldo_*.db")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(30)
                    .ToList();
                foreach (var antiguo in archivos)
                {
                    try { antiguo.Delete(); } catch { }
                }
            }
            catch { }
        }
        catch (Exception ex)
        {
            // No relanzar — el sistema principal NUNCA debe detenerse por fallos de respaldo.
            // El error se escribe en consola para depuración (visible en desarrollo / logs de systemd).
            Console.Error.WriteLine($"[BackupHelper] Error al crear respaldo ({tipoEvento}): {ex.Message}");
        }
    }
}
