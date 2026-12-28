using System;
using System.IO;
using System.Net.Mime;
using System.Reflection;
using System.Text;
using System.Text.Unicode;
using Microsoft.Extensions.Configuration;
using Model.Database;
using Model.Exceptions;
using MySqlConnector;
using Serilog;
using ServerServices.Interfaces;
using Tools.Criptography;
using MySqlCommand = MySqlConnector.MySqlCommand;
using MySqlConnection = MySqlConnector.MySqlConnection;

using ServerServices.SchemaUpgrade;

namespace ServerServices.Services;

public class DatabaseService(
    IConfiguration configuration,
    ILogger logger,
    IConfigurationsService configurationsService,
    IDalService dalService)
    : IDatabaseService
{
    private IConfiguration Configuration { get; } = configuration;
    private ILogger Logger { get; } = logger;
    private IConfigurationsService ConfigurationsService { get; } = configurationsService;

    private IDalService DalService { get; } = dalService;

    public int FixData(string operation)
    {
        using var context = DalService.GetContext();
        
        switch (operation)
        {
            case "riskCatalog":
                var risks = context.Risks.ToList();
                foreach (var risk in risks)
                {
                    var oldCatalogs = risk.RiskCatalogMapping.Split(',');
                    if(oldCatalogs.Length == 0) continue;
                    
                    foreach (var oldCatalogStrId in oldCatalogs)
                    {
                        if(string.IsNullOrEmpty(oldCatalogStrId)) continue;
                        var oldId = Int32.Parse(oldCatalogStrId);
                        var newCatalog = context.RiskCatalogs.FirstOrDefault(rc => rc.Id == oldId);
                        if (newCatalog == null) continue;
                        risk.RiskCatalogs.Add(newCatalog);
                    }
                    
                    context.Risks.Update(risk);
                }
                context.SaveChanges();
                return 0;
            default:
                return -1;
        }
        
        
    }
    
    public DatabaseOperationResult Init(int initialVersion, int targetVersion)
    {
        var result = new DatabaseOperationResult()
        {
            Code = -1,
            Message = "Database did not respond",
            Status = "Error"
        };

        var status = Status();
        
        if(status.Status != "Online")
        {
            result.Code = 10;
            result.Message = status.Status == DatabaseStatus.Misconfigured
                ? status.Message
                : "Database is offline";
            return result;
        }

        // Check if database has structure created. If not, create it.
        var connectionString = DatabaseConnectionStringResolver.Resolve(Configuration);
        
        using var connection = new MySqlConnection(connectionString);
        connection.Open();
        
        var schema = connection.Database;
        
        // Parameterised for the reason given at the other information_schema query below
        // (Track 7 finding NR-2026-021).
        using var command = new MySqlCommand(
            "SELECT * FROM information_schema.tables " +
            "WHERE table_schema = @schema AND table_name = 'settings' LIMIT 1;", connection);
        command.Parameters.AddWithValue("@schema", schema);

        using var reader = command.ExecuteReader();
                
        var tableExists = reader.HasRows;
        reader.Close();
        
        var currentDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        
        int currentDbVersion = 0;
        
        if (tableExists)
        {
            result.Code = 20;
            result.Message = "Database already has tables";
            
            // Check version of the database
        
            using var command2 = new MySqlCommand(
                "select value from settings where name='db_version';", connection);
        
            using var reader2 = command2.ExecuteReader();
            
            if(reader2.Read())
            {
                var isNumeric = int.TryParse(reader2.GetString(0), out currentDbVersion);
                
                if(!isNumeric) throw new Exception("Database version is not numeric");
                
                //currentDbVersion = Int32.Parse(reader2.GetString(0));
            }

            reader2.Close();
            
        }
        
        for (int i = currentDbVersion; i < targetVersion; i++)
        {
            //Lets create the tables
            int dbVersion = i + 1;
                
            var sql = File.ReadAllText(Path.Combine(currentDir!, "DB", "Structure", $"{dbVersion}.sql"));
            
            using var createCmd = new MySqlCommand(sql, connection);

            var readerCreate = createCmd.ExecuteNonQuery();
            
            if(readerCreate != -1)
            {
                result.Message = "Structure created";
                result.Code = 30;
                result.Status = "Success";
            }

                
            // Now let´s add the data
            var sql2 = File.ReadAllText(Path.Combine(currentDir!, "DB", "Data", $"{dbVersion}.sql"));
                
            using var dataCmd = new MySqlCommand(sql2, connection);
                
            var readerResult = dataCmd.ExecuteNonQuery();

            if (readerResult != -1)
            {
                result.Message = "Data imported created";
                result.Code = 40;
                result.Status = "Success";    
            }
                
        }
        
        
        
        return result;

    }

    public DatabaseOperationResult Update(int initialVersion, int targetVersion)
    {
         var result = new DatabaseOperationResult()
        {
            Code = -1,
            Message = "Database did not respond",
            Status = "Error"
        };

        var status = Status();
        
        if(status.Status != "Online")
        {
            result.Code = 10;
            result.Message = status.Status == DatabaseStatus.Misconfigured
                ? status.Message
                : "Database is offline";
            return result;
        }

        // Check if database has structure created. If not, STOP.
        var connectionString = DatabaseConnectionStringResolver.Resolve(Configuration);
        
        using var connection = new MySqlConnection(connectionString);
        connection.Open();
        
        var schema = connection.Database;
        
        // Parameterised for the reason given at the other information_schema query below
        // (Track 7 finding NR-2026-021).
        using var command = new MySqlCommand(
            "SELECT * FROM information_schema.tables " +
            "WHERE table_schema = @schema AND table_name = 'settings' LIMIT 1;", connection);
        command.Parameters.AddWithValue("@schema", schema);

        using var reader = command.ExecuteReader();
                
        var tableExists = reader.HasRows;
        reader.Close();
        
        var currentDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        
        int currentDbVersion = 0;
        
        if (!tableExists)
        {
            result.Code = 50;
            result.Message = "Database is empty ";
            return result;
        }
        
        result.Code = 20;
        result.Message = "Database already has tables";
            
        // Check version of the database
        
        using var command2 = new MySqlCommand(
            "select value from settings where name='db_version';", connection);
        
        using var reader2 = command2.ExecuteReader();

            
        
        if(reader2.Read())
        {
            var isNumeric = int.TryParse(reader2.GetString(0), out currentDbVersion);
                
            if(!isNumeric) throw new Exception("Database version is not numeric");
                
        }

        reader2.Close();

        // A database newer than this build has nothing to apply: without this guard the loop below
        // never runs and the default "Database already has tables" (code 20) leaks out as the answer.
        var versionCheck = DatabaseVersionCheck.Evaluate(currentDbVersion, targetVersion);
        if (versionCheck.State == DatabaseVersionState.AheadOfBuild)
        {
            result.Code = 21;
            result.Message = versionCheck.Message;
            result.Status = "Error";
            return result;
        }

        for (int i = currentDbVersion; i < targetVersion; i++)
        {
            //Lets create the tables
            int dbVersion = i + 1;
                
            var sql = File.ReadAllText(Path.Combine(currentDir!, "DB", "Structure", $"{dbVersion}.sql"));

            if (sql.Length != 0)
            {
                // No command timeout: structural migrations (e.g. the Track 6 collation conversion across
                // ~99 tables, or BLOB->text rewrites) can run well past the default 30s on real data.
                using var createCmd = new MySqlCommand(sql, connection) { CommandTimeout = 0 };

                var readerCreate = createCmd.ExecuteNonQuery();
            
                if(readerCreate != -1)
                {
                    result.Message = "Structure altered";
                    result.Code = 30;
                    result.Status = "Success";
                }
            } 
            
                
            // Now let´s adjust the data
            var sql2 = File.ReadAllText(Path.Combine(currentDir!, "DB", "Data", $"{dbVersion}.sql"));
            
            if(sql2.Length == 0) continue;

            using var dataCmd = new MySqlCommand(sql2, connection) { CommandTimeout = 0 };
                
            var readerResult = dataCmd.ExecuteNonQuery();

            if (readerResult != -1)
            {
                result.Message = "Data altered";
                result.Code = 40;
                result.Status = "Success";    
            }
                
        }
        
        
        
        return result;
    }
    
    private string GetBackupPath(string destinationDir)
    {

        var encrypted = !string.IsNullOrEmpty( ConfigurationsService.GetBackupPassword() );
        
        Directory.CreateDirectory(destinationDir);
        
        var backupPath = Path.Combine(destinationDir, $"backup_{DateTime.Now:yyyyMMddHHmmss}.sql");
        if(encrypted) backupPath += ".enc";
        
        int i = 1;

        while (File.Exists(backupPath))
        {
            backupPath = Path.Combine(destinationDir, $"backup_{DateTime.Now:yyyyMMddHHmmss}_{i++}.sql");
            if(encrypted) backupPath += ".enc";
        }
        
        
        return backupPath;
    }
    
    public void Backup(string destinationDir = @"/backups")
    {
        Logger.Debug("Database Backup requested");

        if (!Directory.Exists(destinationDir))
        {
            Log.Error("Backup directory not found");
            return;
        }
        
        var encrypted = !string.IsNullOrEmpty( ConfigurationsService.GetBackupPassword() );

        // Resolved outside the try: the catch below logs and swallows, and a missing
        // Database:ConnectionString is a configuration fault the caller has to see, not a backup
        // that quietly did nothing.
        var connectionString = DatabaseConnectionStringResolver.Resolve(Configuration);

        try
        {
            string file = GetBackupPath(destinationDir);
            using (var conn = new MySqlConnection(connectionString))
            {
                using (var cmd = new MySqlCommand())
                {
                    cmd.CommandTimeout = 0;
                    using (var mb = new MySqlBackup(cmd))
                    {
                        cmd.Connection = conn;
                        conn.Open();

                        if (encrypted)
                        {
                            var memoryStream = new MemoryStream();
                            mb.ExportToStream(memoryStream);
                            
                            var pwd = ConfigurationsService.GetBackupPassword();

                            //var strdata = Encoding.UTF8.GetString(memoryStream.ToArray());
                            
                            var result = AES.EncryptStream(memoryStream, pwd);
                            
                            //var result = AES.Encrypt(strdata, pwd);
                        
                            using var filer = File.Open(file, FileMode.OpenOrCreate);
                            var bytes = Encoding.UTF8.GetBytes(result);
                            filer.WriteAsync(bytes, 0, bytes.Length);
                            
                            filer.Close();
                        }
                        else
                        {
                            //var backupData = mb.ExportToString(); 
                            mb.ExportToFile(file);
                        }
                        
                        conn.Close();
                    }
                }
            }

        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Database Backup error");
        }
    }

    public void Restore(string sourceFile, string backupPwd = "")
    {
        Logger.Debug("Database Restore requested");
        //var encrypted = !string.IsNullOrEmpty( ConfigurationsService.GetBackupPassword() );
        var encrypted = !string.IsNullOrEmpty(backupPwd);
        if(!sourceFile.StartsWith('/')) sourceFile = Path.Combine(@"/backups", sourceFile);
        
        
        if (!File.Exists(sourceFile)) throw new Exception("File does not exist");

        // Outside the try for the same reason as Backup: this catch swallows.
        var connectionString = DatabaseConnectionStringResolver.Resolve(Configuration);

        try
        {
            using var conn = new MySqlConnection(connectionString);
            using var cmd = new MySqlCommand();
            using var mb = new MySqlBackup(cmd);
            
            cmd.CommandTimeout = 0;
            cmd.Connection = conn;
            conn.Open();
            

            if (encrypted)
            {
                using var stream = new MemoryStream();

                //var fileData = File.ReadAllText(sourceFile);

                var fileBytes = File.ReadAllBytes(sourceFile);
                
                var data = Encoding.UTF8.GetString(fileBytes);
                
                var openData = AES.Decrypt(data, backupPwd);
                
                var bytes = Encoding.UTF8.GetBytes(openData);
                stream.Write(bytes, 0, bytes.Length);
                
                mb.ImportFromStream(stream);
                
            }else mb.ImportFromFile(sourceFile);
            conn.Close();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Database restore error:" + ex.Message);
        }
    }
    public DatabaseStatus Status()
    {
        Logger.Debug("Database Status requested");
        
        var dbStatus = new DatabaseStatus()
        {
            Message = "Database did not respond",
            Status = "Offline"
        };

        string connectionString;
        try
        {
            connectionString = DatabaseConnectionStringResolver.Resolve(Configuration);
        }
        catch (DatabaseConnectionStringMissingException ex)
        {
            // Reported instead of thrown: Status() is the probe every other path checks first, so it
            // has to keep returning. But the answer is not "Offline" — nothing was contacted — and
            // calling it that is what previously sent operators looking at the database server.
            // A one-line log, not the exception: a stack trace for a configuration mistake buries
            // the line that matters, and the full remedy travels in the returned message.
            Logger.Error("Database status: {SettingKey} is not configured; an empty connection string "
                         + "would silently default to localhost:3306", DatabaseConnectionStringResolver.SettingKey);
            dbStatus.Status = DatabaseStatus.Misconfigured;
            dbStatus.Message = ex.Message;
            return dbStatus;
        }

        try
        {
            using var connection = new MySqlConnection(connectionString);
            connection.Open();

            if (connection.Ping())
            {

                dbStatus.Message = "Connection established";
                dbStatus.Status = "Online";
                dbStatus.ServerVersion = connection.ServerVersion;

                var schema = connection.Database;

                // Track 7 finding NR-2026-021: the schema name came from the connection string, so
                // this was never reachable by a request — but a database name is still a value being
                // pasted into SQL, and "not currently attacker-controlled" is the kind of premise
                // that quietly stops being true. Parameterised because there is no reason not to be.
                using var command = new MySqlCommand(
                    "SELECT SCHEMA_NAME FROM INFORMATION_SCHEMA.SCHEMATA WHERE SCHEMA_NAME = @schema",
                    connection);
                command.Parameters.AddWithValue("@schema", schema);
                using var reader = command.ExecuteReader();
                
                var schemaExists = reader.HasRows;
                
                if(schemaExists) dbStatus.Message = "Schema Exists";
                else
                {
                    dbStatus.Message = "Schema does not exist";
                    connection.Close();
                    return dbStatus;
                }
                
                reader.Close();
                
                using var command2 = new MySqlCommand(
                    "SELECT * FROM information_schema.tables " +
                    "WHERE table_schema = @schema AND table_name = 'settings' LIMIT 1;", connection);
                command2.Parameters.AddWithValue("@schema", schema);

                using var reader2 = command2.ExecuteReader();
                
                var tableExists = reader2.HasRows;
                
                if(tableExists) dbStatus.Message = "Tables Exists";
                else
                {
                    dbStatus.Message = "Tables does not exist";
                    connection.Close();
                    return dbStatus;
                }
                reader2.Close();
                
                using var command3 = new MySqlCommand(
                    "select value from settings where name='db_version';", connection);
                
                using var reader3 = command3.ExecuteReader();

                if(reader3.Read())
                {
                    dbStatus.Message = "All good";
                    dbStatus.Version = reader3.GetString(0);
                }

                reader3.Close();
            }
            
            connection.Close();

        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Database status error");
        }

        return dbStatus;
        
    }
}