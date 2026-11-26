using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using LogAnalyser.Models;
using Npgsql;
using System.IO;
using System.Collections.Generic;
using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace LogAnalyser.Controllers
{
    public class HomeController : Controller
    {
        private readonly IConfiguration _configuration;

        public HomeController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        private string GetConnectionString()
        {
            string? connString = _configuration.GetConnectionString("PostgresConnection");
            if (string.IsNullOrEmpty(connString))
            {
                connString = "Host=localhost;Port=5432;Database=ucb_logs;Username=postgres;Password=12345;Timeout=600;CommandTimeout=600;";
            }
            return connString;
        }

        public IActionResult Index()
        {
            LoadDashboardSummary();
            return View();
        }

        public IActionResult UploadPage()
        {
            return View();
        }

        private void LoadDashboardSummary()
        {
            string connString = GetConnectionString();
            int totalErrors = 0, totalWarnings = 0, totalInfos = 0, totalDebugs = 0;
            
            var appNamesList = new List<string> { "uCollect", "TSMS", "LOPS", "CCP", "CIB Inq", "CreditX", "Ulimit" };
            var errorCounts = new List<int>();
            var warningCounts = new List<int>();
            var debugCounts = new List<int>();
            var infoCounts = new List<int>();

            try
            {
                using (var connection = new NpgsqlConnection(connString))
                {
                    connection.Open();
                    
                    string query = "SELECT LogType, COUNT(*) FROM LogEntries GROUP BY LogType;";
                    using (var cmd = new NpgsqlCommand(query, connection))
                    {
                        cmd.CommandTimeout = 600;
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string type = reader.IsDBNull(0) ? "" : reader.GetString(0).Trim().ToUpper();
                                int count = reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetInt64(1));

                                if (type == "ERROR") totalErrors = count;
                                else if (type == "WARNING") totalWarnings = count;
                                else if (type == "DEBUG") totalDebugs = count;
                                else if (type == "INFO") totalInfos = count;
                            }
                        }
                    }

                    foreach (var app in appNamesList)
                    {
                        int err = 0, warn = 0, dbg = 0, inf = 0;
                        string appStatQuery = "SELECT UPPER(TRIM(LogType)), COUNT(*) FROM LogEntries WHERE TRIM(AppType) ILIKE @app GROUP BY UPPER(TRIM(LogType));";
                        using (var cmd = new NpgsqlCommand(appStatQuery, connection))
                        {
                            cmd.CommandTimeout = 600;
                            cmd.Parameters.AddWithValue("@app", "%" + app.Trim() + "%");
                            using (var reader = cmd.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    string lType = reader.IsDBNull(0) ? "" : reader.GetString(0);
                                    int lCnt = reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetInt64(1));
                                    if (lType == "ERROR") err = lCnt;
                                    else if (lType == "WARNING") warn = lCnt;
                                    else if (lType == "DEBUG") dbg = lCnt;
                                    else if (lType == "INFO") inf = lCnt;
                                }
                            }
                        }
                        errorCounts.Add(err);
                        warningCounts.Add(warn);
                        debugCounts.Add(dbg);
                        infoCounts.Add(inf);
                    }
                }
            }
            catch (Exception) { }

            ViewBag.ErrorCount = totalErrors;
            ViewBag.WarningCount = totalWarnings;
            ViewBag.DebugCount = totalDebugs;
            ViewBag.InfoCount = totalInfos;
            
            ViewBag.AppNames = System.Text.Json.JsonSerializer.Serialize(appNamesList);
            ViewBag.AppErrorCounts = System.Text.Json.JsonSerializer.Serialize(errorCounts);
            ViewBag.AppWarningCounts = System.Text.Json.JsonSerializer.Serialize(warningCounts);
            ViewBag.AppDebugCounts = System.Text.Json.JsonSerializer.Serialize(debugCounts);
            ViewBag.AppInfoCounts = System.Text.Json.JsonSerializer.Serialize(infoCounts);
        }

       [HttpGet]
        [Route("Home/GetTrendData")]
        [Route("GetTrendData")]
        public async Task<IActionResult> GetTrendData(int days = 7, string appType = "All", string logType = "All")
        {
            string connString = GetConnectionString();
            var labels = new List<string>();
            var datasets = new Dictionary<string, List<long>>();

            for (int i = days - 1; i >= 0; i--)
            {
                labels.Add(DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd"));
            }

            string[] types = logType == "All" ? new[] { "ERROR", "WARNING", "DEBUG", "INFO" } : new[] { logType.ToUpper() };
            foreach (var t in types)
            {
                datasets[t] = new List<long>(new long[days]);
            }

            try
            {
                using (var connection = new NpgsqlConnection(connString))
                {
                    await connection.OpenAsync();

                    string sql = @"SELECT TO_CHAR(CreatedAt::date, 'YYYY-MM-DD') as log_date, UPPER(TRIM(LogType)) as l_type, COUNT(*) 
                                   FROM LogEntries 
                                   WHERE CreatedAt >= CURRENT_DATE - INTERVAL '" + (days - 1) + " days'";

                    if (appType != "All" && !string.IsNullOrEmpty(appType))
                    {
                        sql += " AND TRIM(AppType) ILIKE @app";
                    }
                    if (logType != "All" && !string.IsNullOrEmpty(logType))
                    {
                        sql += " AND UPPER(TRIM(LogType)) = @ltype";
                    }

                    sql += " GROUP BY log_date, l_type ORDER BY log_date ASC;";

                    using (var cmd = new NpgsqlCommand(sql, connection))
                    {
                        cmd.CommandTimeout = 300;
                        if (appType != "All" && !string.IsNullOrEmpty(appType))
                        {
                            cmd.Parameters.AddWithValue("@app", "%" + appType.Trim() + "%");
                        }
                        if (logType != "All" && !string.IsNullOrEmpty(logType))
                        {
                            cmd.Parameters.AddWithValue("@ltype", logType.ToUpper().Trim());
                        }

                        var dbData = new Dictionary<string, Dictionary<string, long>>();

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                string dt = reader.GetString(0);
                                string tp = reader.GetString(1);
                                long cnt = reader.GetInt64(2);

                                if (!dbData.ContainsKey(dt)) dbData[dt] = new Dictionary<string, long>();
                                dbData[dt][tp] = cnt;
                            }
                        }

                        for (int i = 0; i < labels.Count; i++)
                        {
                            string dt = labels[i];
                            foreach (var t in types)
                            {
                                long val = 0;
                                if (dbData.ContainsKey(dt) && dbData[dt].ContainsKey(t))
                                {
                                    val = dbData[dt][t];
                                }
                                datasets[t][i] = val;
                            }
                        }
                    }
                }
            }
            catch (Exception) { }

            return Json(new { labels = labels, datasets = datasets });
        }

        [HttpPost]
        public IActionResult UploadLog(IFormFile logFile, string selectedApp)
        {
            if (logFile == null || logFile.Length == 0 || string.IsNullOrEmpty(selectedApp))
            {
                TempData["UploadStatus"] = "Failed";
                TempData["UploadMessage"] = "Upload Failed! Please select a valid file and application type.";
                return RedirectToAction("UploadPage");
            }

            string fileName = logFile.FileName.ToLower();
            string selectedAppLower = selectedApp.ToLower();

            if (!fileName.Contains(selectedAppLower) && !IsContentMatchingApp(logFile, selectedAppLower))
            {
                TempData["UploadStatus"] = "Failed";
                TempData["UploadMessage"] = $"Validation Error: The file '{logFile.FileName}' does not belong to the selected application type '{selectedApp}'. Please select the correct category.";
                return RedirectToAction("UploadPage");
            }

            string connString = GetConnectionString();
            int insertedRows = 0;
            int duplicateRows = 0;
            int totalLines = 0;

            try
            {
                using (var connection = new NpgsqlConnection(connString))
                {
                    connection.Open();

                    var existingHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using (var loadCmd = new NpgsqlCommand("SELECT LogHash FROM LogEntries WHERE AppType ILIKE @app AND LogHash IS NOT NULL", connection))
                    {
                        loadCmd.Parameters.AddWithValue("@app", "%" + selectedApp.Trim() + "%");
                        loadCmd.CommandTimeout = 600;
                        using (var reader = loadCmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                if (!reader.IsDBNull(0)) existingHashes.Add(reader.GetString(0));
                            }
                        }
                    }

                    using (var transaction = connection.BeginTransaction())
                    {
                        using (var stream = logFile.OpenReadStream())
                        using (var reader = new StreamReader(stream))
                        {
                            string? line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                string trimmedDesc = line.Trim();
                                if (string.IsNullOrEmpty(trimmedDesc)) continue;
                                totalLines++;

                                string logType = "INFO";
                                if (trimmedDesc.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || 
                                    trimmedDesc.Contains("ERR", StringComparison.OrdinalIgnoreCase) || 
                                    trimmedDesc.Contains("FAIL", StringComparison.OrdinalIgnoreCase) || 
                                    trimmedDesc.Contains("EXCEPTION", StringComparison.OrdinalIgnoreCase))
                                    logType = "ERROR";
                                else if (trimmedDesc.Contains("WARNING", StringComparison.OrdinalIgnoreCase) || 
                                         trimmedDesc.Contains("WARN", StringComparison.OrdinalIgnoreCase))
                                    logType = "WARNING";
                                else if (trimmedDesc.Contains("DEBUG", StringComparison.OrdinalIgnoreCase) || 
                                         trimmedDesc.Contains("DBG", StringComparison.OrdinalIgnoreCase))
                                    logType = "DEBUG";
                                else
                                    logType = "INFO";

                                using (var md5 = System.Security.Cryptography.MD5.Create())
                                {
                                    byte[] inputBytes = System.Text.Encoding.UTF8.GetBytes(selectedApp + trimmedDesc);
                                    byte[] hashBytes = md5.ComputeHash(inputBytes);
                                    string logHash = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();

                                    if (!existingHashes.Contains(logHash))
                                    {
                                        existingHashes.Add(logHash); 

                                        using (var insertCmd = new NpgsqlCommand("INSERT INTO LogEntries (AppType, LogType, Description, CreatedAt, LogHash) VALUES (@app, @type, @desc, NOW(), @hash) ON CONFLICT DO NOTHING", connection, transaction))
                                        {
                                            insertCmd.CommandTimeout = 600;
                                            insertCmd.Parameters.AddWithValue("@app", selectedApp);
                                            insertCmd.Parameters.AddWithValue("@type", logType);
                                            insertCmd.Parameters.AddWithValue("@desc", trimmedDesc);
                                            insertCmd.Parameters.AddWithValue("@hash", logHash);
                                            int affected = insertCmd.ExecuteNonQuery();
                                            if (affected > 0) insertedRows++;
                                            else duplicateRows++;
                                        }
                                    }
                                    else
                                    {
                                        duplicateRows++;
                                    }
                                }
                            }
                        }
                        transaction.Commit();
                    }
                }

                if (insertedRows == 0 && totalLines > 0)
                {
                    TempData["UploadStatus"] = "Error";
                    TempData["UploadMessage"] = "Upload Failed! All log entries in this file have already been uploaded previously (Duplicate File).";
                }
                else
                {
                    TempData["UploadStatus"] = "Success";
                    TempData["UploadMessage"] = $"{insertedRows} new log(s) successfully added for {selectedApp}. ({duplicateRows} duplicates ignored).";
                }
            }
            catch (Exception ex)
            {
                TempData["UploadStatus"] = "Failed";
                TempData["UploadMessage"] = "Upload Failed! Error: " + ex.Message;
            }

            return RedirectToAction("UploadPage");
        }

        private bool IsContentMatchingApp(IFormFile file, string appName)
        {
            try
            {
                using (var stream = file.OpenReadStream())
                using (var reader = new StreamReader(stream))
                {
                    string sampleContent = "";
                    for (int i = 0; i < 5; i++)
                    {
                        string? line = reader.ReadLine();
                        if (line != null) sampleContent += line.ToLower() + " ";
                    }
                    return sampleContent.Contains(appName);
                }
            }
            catch { return true; }
        }

        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [Route("Home/GetLiveAppDistribution")]
        [Route("GetLiveAppDistribution")]
        public async Task<IActionResult> GetLiveAppDistribution()
        {
            string connString = GetConnectionString();
            var apps = new[] { "uCollect", "TSMS", "LOPS", "CCP", "CIB Inq", "CreditX", "Ulimit" };
            var errors = new long[apps.Length];
            var warnings = new long[apps.Length];
            var debugs = new long[apps.Length];
            var infos = new long[apps.Length];

            DateTime bdNow = DateTime.UtcNow.AddHours(6);
            string activeDateStr = bdNow.ToString("dd MMM yyyy");

            try
            {
                using (var connection = new NpgsqlConnection(connString))
                {
                    await connection.OpenAsync();

                    string dateSql = @"
                        SELECT COALESCE(
                            TO_CHAR(MAX(CreatedAt), 'YYYY-MM-DD'),
                            TO_CHAR(CURRENT_DATE, 'YYYY-MM-DD')
                        )
                        FROM LogEntries
                        WHERE CreatedAt IS NOT NULL;";

                    string targetDateIso = bdNow.ToString("yyyy-MM-dd");
                    using (var dateCmd = new NpgsqlCommand(dateSql, connection))
                    {
                        dateCmd.CommandTimeout = 300;
                        var dateResult = await dateCmd.ExecuteScalarAsync();
                        if (dateResult != null && dateResult != DBNull.Value && !string.IsNullOrWhiteSpace(dateResult.ToString()))
                        {
                            targetDateIso = dateResult.ToString()!.Trim();
                        }
                    }

                    if (DateTime.TryParseExact(targetDateIso, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime parsedDate))
                    {
                        activeDateStr = parsedDate.ToString("dd MMM yyyy");
                    }

                    string query = @"
                        SELECT TRIM(AppType), UPPER(TRIM(LogType)), COUNT(*)
                        FROM LogEntries
                        WHERE CreatedAt::date = TO_DATE(@targetDate, 'YYYY-MM-DD')
                        GROUP BY TRIM(AppType), UPPER(TRIM(LogType));";

                    using (var cmd = new NpgsqlCommand(query, connection))
                    {
                        cmd.CommandTimeout = 300;
                        cmd.Parameters.AddWithValue("@targetDate", targetDateIso);

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                string dbApp = reader.IsDBNull(0) ? "" : reader.GetString(0).Trim();
                                string dbType = reader.IsDBNull(1) ? "" : reader.GetString(1).Trim();
                                long cnt = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);

                                int idx = Array.FindIndex(apps, a => dbApp.Contains(a, StringComparison.OrdinalIgnoreCase));
                                if (idx >= 0)
                                {
                                    if (dbType == "ERROR") errors[idx] += cnt;
                                    else if (dbType == "WARNING") warnings[idx] += cnt;
                                    else if (dbType == "DEBUG") debugs[idx] += cnt;
                                    else if (dbType == "INFO") infos[idx] += cnt;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception) { }

            return Json(new
            {
                appNames = apps,
                errors = errors,
                warnings = warnings,
                debugs = debugs,
                infos = infos,
                activeDate = activeDateStr,
                updatedOn = bdNow.ToString("hh:mm:ss tt")
            });
        }

        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [Route("Home/GetFrequentErrors")]
        [Route("GetFrequentErrors")]
        public async Task<IActionResult> GetFrequentErrors()
        {
            string connString = GetConnectionString();
            var frequentErrors = new List<object>();
            long totalErrorLogs = 0;

            try
            {
                using (var connection = new NpgsqlConnection(connString))
                {
                    await connection.OpenAsync();

                    string totalSql = "SELECT COUNT(*) FROM LogEntries WHERE UPPER(TRIM(LogType)) = 'ERROR';";
                    using (var totalCmd = new NpgsqlCommand(totalSql, connection))
                    {
                        totalCmd.CommandTimeout = 300;
                        var res = await totalCmd.ExecuteScalarAsync();
                        totalErrorLogs = res != null && res != DBNull.Value ? Convert.ToInt64(res) : 0;
                    }

                    string sql = @"
                        SELECT 
                            TRIM(
                                REGEXP_REPLACE(
                                    REGEXP_REPLACE(
                                        Description,
                                        '^(\[[^\]]+\]\s*|\d{4}-\d{2}-\d{2}[T\s]\d{2}:\d{2}:\d{2}(\.\d+)?\s*(ERROR|ERR)?\s*[-:]?\s*)',
                                        '',
                                        'i'
                                    ),
                                    '\b\d{6,}\b',
                                    '#',
                                    'g'
                                )
                            ) AS clean_msg,
                            STRING_AGG(DISTINCT TRIM(AppType), ', ') AS apps,
                            COUNT(*) AS err_count,
                            COALESCE(TO_CHAR(MIN(CreatedAt), 'YYYY-MM-DD HH24:MI:SS'), '') AS first_seen_str,
                            COALESCE(TO_CHAR(MAX(CreatedAt), 'YYYY-MM-DD HH24:MI:SS'), '') AS last_seen_str
                        FROM LogEntries
                        WHERE UPPER(TRIM(LogType)) = 'ERROR'
                          AND Description IS NOT NULL
                          AND TRIM(Description) <> ''
                        GROUP BY clean_msg
                        HAVING COUNT(*) > 1
                        ORDER BY err_count DESC
                        LIMIT 10;";

                    using (var cmd = new NpgsqlCommand(sql, connection))
                    {
                        cmd.CommandTimeout = 300;
                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                string msg = reader.IsDBNull(0) ? "Unknown Error" : reader.GetString(0).Trim();
                                string apps = reader.IsDBNull(1) ? "Unknown" : reader.GetString(1);
                                long count = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
                                string firstStr = reader.IsDBNull(3) ? "" : reader.GetString(3);
                                string lastStr = reader.IsDBNull(4) ? "" : reader.GetString(4);

                                DateTime parsedFirst, parsedLast;
                                bool hasFirst = DateTime.TryParse(firstStr, out parsedFirst);
                                bool hasLast = DateTime.TryParse(lastStr, out parsedLast);

                                double sharePercent = totalErrorLogs > 0 ? Math.Round((double)count * 100 / totalErrorLogs, 1) : 0;

                                string frequencyText = $"{count} times";
                                string badgeLevel = "Recurring";

                                if (hasFirst && hasLast && count > 1)
                                {
                                    double totalMinutes = (parsedLast - parsedFirst).TotalMinutes;
                                    if (totalMinutes < 1)
                                    {
                                        frequencyText = $"{count}x in < 1 min (Burst)";
                                        badgeLevel = "Critical Burst";
                                    }
                                    else
                                    {
                                        double avgMinutes = totalMinutes / (count - 1);
                                        if (avgMinutes < 60)
                                            frequencyText = $"Every ~{Math.Max(1, Math.Round(avgMinutes))} min";
                                        else if (avgMinutes < 1440)
                                            frequencyText = $"Every ~{Math.Round(avgMinutes / 60, 1)} hrs";
                                        else
                                            frequencyText = $"Every ~{Math.Round(avgMinutes / 1440, 1)} days";

                                        if (avgMinutes <= 15 || sharePercent >= 15) badgeLevel = "High Frequency";
                                        else if (avgMinutes <= 120 || sharePercent >= 5) badgeLevel = "Frequent";
                                    }
                                }

                                string shortLabel = msg.Length > 36 ? msg.Substring(0, 36) + "..." : msg;

                                frequentErrors.Add(new
                                {
                                    shortLabel = shortLabel,
                                    fullMessage = msg,
                                    appType = apps,
                                    count = count,
                                    sharePercent = sharePercent,
                                    frequencyText = frequencyText,
                                    badgeLevel = badgeLevel,
                                    lastSeen = hasLast ? parsedLast.ToString("dd MMM yyyy, hh:mm tt") : "N/A"
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception) { }

            return Json(new { items = frequentErrors, totalErrors = totalErrorLogs });
        }

        [HttpGet]
        [Route("Home/GetGlobalLogsByType")]
        [Route("GetGlobalLogsByType")]
        public async Task<IActionResult> GetGlobalLogsByType(string logType, int page = 1, int pageSize = 1000)
        {
            string connString = GetConnectionString();
            var logList = new List<object>();
            long totalRecords = 0;
            if (page < 1) page = 1;
            int offset = (page - 1) * pageSize;

            try
            {
                using (var connection = new NpgsqlConnection(connString))
                {
                    await connection.OpenAsync();

                    // Total number of logs of this type (for the pagination footer).
                    using (var countCmd = new NpgsqlCommand("SELECT COUNT(*) FROM LogEntries WHERE UPPER(TRIM(LogType)) = UPPER(TRIM(@type))", connection))
                    {
                        countCmd.Parameters.AddWithValue("@type", (logType ?? "").Trim());
                        countCmd.CommandTimeout = 300;
                        var res = await countCmd.ExecuteScalarAsync();
                        totalRecords = res != null && res != DBNull.Value ? Convert.ToInt64(res) : 0;
                    }

                    string query = @"WITH NumberedLogs AS (
                                        SELECT
                                            ROW_NUMBER() OVER (PARTITION BY TRIM(AppType) ORDER BY CreatedAt DESC, ctid ASC) AS app_sl,
                                            AppType, LogType, Description, CreatedAt
                                        FROM LogEntries
                                     )
                                     SELECT app_sl, AppType, LogType, Description, COALESCE(TO_CHAR(CreatedAt, 'YYYY-MM-DD HH24:MI:SS'), '')
                                     FROM NumberedLogs
                                     WHERE UPPER(TRIM(LogType)) = UPPER(TRIM(@type))
                                     ORDER BY CreatedAt DESC
                                     LIMIT @limit OFFSET @offset";
                    using (var cmd = new NpgsqlCommand(query, connection))
                    {
                        cmd.Parameters.AddWithValue("@type", (logType ?? "").Trim());
                        cmd.Parameters.AddWithValue("@limit", pageSize);
                        cmd.Parameters.AddWithValue("@offset", offset);
                        cmd.CommandTimeout = 300;

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                long appSl = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                                logList.Add(new
                                {
                                    sl = $"LOG{appSl:D3}",
                                    appType = reader.IsDBNull(1) ? "Unknown" : reader.GetString(1),
                                    logType = reader.IsDBNull(2) ? "INFO" : reader.GetString(2),
                                    description = reader.IsDBNull(3) ? "" : reader.GetString(3),
                                    createdAt = reader.IsDBNull(4) ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") : reader.GetString(4)
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception) { }

            int totalPages = (int)Math.Ceiling((double)totalRecords / pageSize);

            return Json(new
            {
                logs = logList,
                totalRecords = totalRecords,
                totalPages = totalPages,
                currentPage = page,
                pageSize = pageSize
            });
        }

        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [Route("Home/GetAppLogs")]
        [Route("GetAppLogs")]
        public async Task<IActionResult> GetAppLogs(string appName, string search = "", string logType = "All", string fromTime = "", string toTime = "", int page = 1)
        {
            string targetApp = string.IsNullOrWhiteSpace(appName) ? "Ulimit" : System.Net.WebUtility.UrlDecode(appName).Trim();
            if (page < 1) page = 1;
            int pageSize = 1000;
            int offset = (page - 1) * pageSize;

            string connString = GetConnectionString();
            var logs = new List<object>();
            long totalFilteredRecords = 0;

            try
            {
                using (var connection = new NpgsqlConnection(connString))
                {
                    await connection.OpenAsync();

                    string filterConditions = "";
                    if (!string.IsNullOrEmpty(logType) && logType != "All")
                        filterConditions += " AND UPPER(TRIM(LogType)) = @logType";
                    if (!string.IsNullOrWhiteSpace(search))
                        filterConditions += " AND Description ILIKE @search";

                    DateTime parsedFrom, parsedTo;
                    bool hasFrom = DateTime.TryParse(fromTime, out parsedFrom);
                    bool hasTo = DateTime.TryParse(toTime, out parsedTo);
                    if (hasFrom) filterConditions += " AND CreatedAt >= @fromTime";
                    if (hasTo) filterConditions += " AND CreatedAt <= @toTime";

                    string totalCountSql = "SELECT COUNT(*) FROM LogEntries WHERE TRIM(AppType) ILIKE @app" + filterConditions + ";";
                    using (var totalCmd = new NpgsqlCommand(totalCountSql, connection))
                    {
                        totalCmd.CommandTimeout = 300;
                        totalCmd.Parameters.AddWithValue("app", "%" + targetApp + "%");
                        if (!string.IsNullOrEmpty(logType) && logType != "All") totalCmd.Parameters.AddWithValue("logType", logType.Trim().ToUpper());
                        if (!string.IsNullOrWhiteSpace(search)) totalCmd.Parameters.AddWithValue("search", "%" + search.Trim() + "%");
                        if (hasFrom) totalCmd.Parameters.AddWithValue("fromTime", parsedFrom);
                        if (hasTo) totalCmd.Parameters.AddWithValue("toTime", parsedTo);

                        var res = await totalCmd.ExecuteScalarAsync();
                        totalFilteredRecords = res != null && res != DBNull.Value ? Convert.ToInt64(res) : 0;
                    }

                    string query = @"WITH NumberedLogs AS (
                                        SELECT
                                            ROW_NUMBER() OVER (ORDER BY CreatedAt DESC, ctid ASC) AS orig_sl,
                                            AppType,
                                            LogType,
                                            Description,
                                            CreatedAt
                                        FROM LogEntries
                                        WHERE TRIM(AppType) ILIKE @app
                                     )
                                     SELECT orig_sl, AppType, LogType, Description, COALESCE(TO_CHAR(CreatedAt, 'YYYY-MM-DD HH24:MI:SS'), '')
                                     FROM NumberedLogs
                                     WHERE 1=1" + filterConditions + @"
                                     ORDER BY orig_sl ASC
                                     LIMIT @limit OFFSET @offset;";

                    using (var cmd = new NpgsqlCommand(query, connection))
                    {
                        cmd.CommandTimeout = 300;
                        cmd.Parameters.AddWithValue("app", "%" + targetApp + "%");
                        if (!string.IsNullOrEmpty(logType) && logType != "All") cmd.Parameters.AddWithValue("logType", logType.Trim().ToUpper());
                        if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("search", "%" + search.Trim() + "%");
                        if (hasFrom) cmd.Parameters.AddWithValue("fromTime", parsedFrom);
                        if (hasTo) cmd.Parameters.AddWithValue("toTime", parsedTo);
                        cmd.Parameters.AddWithValue("limit", pageSize);
                        cmd.Parameters.AddWithValue("offset", offset);

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            while (await reader.ReadAsync())
                            {
                                long originalSl = reader.GetInt64(0);
                                string timeStr = reader.IsDBNull(4) ? "" : reader.GetString(4);
                                string descStr = reader.IsDBNull(3) ? "" : reader.GetString(3);

                                logs.Add(new
                                {
                                    sl = $"LOG{originalSl:D3}",
                                    appType = reader.IsDBNull(1) ? targetApp : reader.GetString(1),
                                    type = reader.IsDBNull(2) ? "INFO" : reader.GetString(2).Trim().ToUpper(),
                                    description = string.IsNullOrEmpty(timeStr) ? descStr : $"[{timeStr}] {descStr}"
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception) { }

            int totalPages = (int)Math.Ceiling((double)totalFilteredRecords / pageSize);

            return Json(new
            {
                logs = logs,
                totalRecords = totalFilteredRecords,
                totalPages = totalPages,
                currentPage = page,
                pageSize = pageSize
            });
        }

        [HttpGet]
        [Route("Home/AppDashboard")]
        [Route("AppDashboard")]
        public IActionResult AppDashboard(string appName, string search, string logType = "All", string fromTime = "", string toTime = "", int page = 1)
        {
            string targetApp = string.IsNullOrWhiteSpace(appName) ? "Ulimit" : System.Net.WebUtility.UrlDecode(appName).Trim();
            if (page < 1) page = 1;
            int pageSize = 1000;
            int offset = (page - 1) * pageSize;

            string connString = GetConnectionString();
            var logs = new List<LogModel>();
            int errCount = 0, warnCount = 0, debugCount = 0, infoCount = 0;
            long totalFilteredRecords = 0;

            try
            {
                using (var connection = new NpgsqlConnection(connString))
                {
                    connection.Open();

                    string countQuery = "SELECT UPPER(TRIM(LogType)), COUNT(*) FROM LogEntries WHERE TRIM(AppType) ILIKE @app GROUP BY UPPER(TRIM(LogType));";
                    using (var countCmd = new NpgsqlCommand(countQuery, connection))
                    {
                        countCmd.CommandTimeout = 300;
                        countCmd.Parameters.AddWithValue("app", "%" + targetApp + "%");
                        using (var reader = countCmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string type = reader.IsDBNull(0) ? "" : reader.GetString(0);
                                int count = reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetInt64(1));

                                if (type == "ERROR") errCount = count;
                                else if (type == "WARNING") warnCount = count;
                                else if (type == "DEBUG") debugCount = count;
                                else if (type == "INFO") infoCount = count;
                            }
                        }
                    }

                    string filterConditions = "";

                    if (!string.IsNullOrEmpty(logType) && logType != "All")
                    {
                        filterConditions += " AND UPPER(TRIM(LogType)) = @logType";
                    }

                    if (!string.IsNullOrWhiteSpace(search))
                    {
                        filterConditions += " AND Description ILIKE @search";
                    }

                    DateTime parsedFrom, parsedTo;
                    bool hasFrom = DateTime.TryParse(fromTime, out parsedFrom);
                    bool hasTo = DateTime.TryParse(toTime, out parsedTo);

                    if (hasFrom)
                    {
                        filterConditions += " AND CreatedAt >= @fromTime";
                    }
                    if (hasTo)
                    {
                        filterConditions += " AND CreatedAt <= @toTime";
                    }

                    string totalCountSql = "SELECT COUNT(*) FROM LogEntries WHERE TRIM(AppType) ILIKE @app" + filterConditions + ";";
                    using (var totalCmd = new NpgsqlCommand(totalCountSql, connection))
                    {
                        totalCmd.CommandTimeout = 300;
                        totalCmd.Parameters.AddWithValue("app", "%" + targetApp + "%");
                        if (!string.IsNullOrEmpty(logType) && logType != "All") totalCmd.Parameters.AddWithValue("logType", logType.Trim().ToUpper());
                        if (!string.IsNullOrWhiteSpace(search)) totalCmd.Parameters.AddWithValue("search", "%" + search.Trim() + "%");
                        if (hasFrom) totalCmd.Parameters.AddWithValue("fromTime", parsedFrom);
                        if (hasTo) totalCmd.Parameters.AddWithValue("toTime", parsedTo);

                        var res = totalCmd.ExecuteScalar();
                        totalFilteredRecords = res != null && res != DBNull.Value ? Convert.ToInt64(res) : 0;
                    }

                    string query = @"WITH NumberedLogs AS (
                                        SELECT 
                                            ROW_NUMBER() OVER (ORDER BY CreatedAt DESC, ctid ASC) AS orig_sl,
                                            AppType,
                                            LogType,
                                            Description,
                                            CreatedAt
                                        FROM LogEntries
                                        WHERE TRIM(AppType) ILIKE @app
                                     )
                                     SELECT orig_sl, AppType, LogType, Description, COALESCE(TO_CHAR(CreatedAt, 'YYYY-MM-DD HH24:MI:SS'), '')
                                     FROM NumberedLogs
                                     WHERE 1=1" + filterConditions + @"
                                     ORDER BY orig_sl ASC
                                     LIMIT @limit OFFSET @offset;";

                    using (var cmd = new NpgsqlCommand(query, connection))
                    {
                        cmd.CommandTimeout = 300;
                        cmd.Parameters.AddWithValue("app", "%" + targetApp + "%");
                        if (!string.IsNullOrEmpty(logType) && logType != "All") cmd.Parameters.AddWithValue("logType", logType.Trim().ToUpper());
                        if (!string.IsNullOrWhiteSpace(search)) cmd.Parameters.AddWithValue("search", "%" + search.Trim() + "%");
                        if (hasFrom) cmd.Parameters.AddWithValue("fromTime", parsedFrom);
                        if (hasTo) cmd.Parameters.AddWithValue("toTime", parsedTo);
                        cmd.Parameters.AddWithValue("limit", pageSize);
                        cmd.Parameters.AddWithValue("offset", offset);

                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                long originalSl = reader.GetInt64(0);
                                string timeStr = reader.IsDBNull(4) ? "" : reader.GetString(4);
                                string descStr = reader.IsDBNull(3) ? "" : reader.GetString(3);

                                logs.Add(new LogModel
                                {
                                    SL = $"LOG{originalSl:D3}",
                                    AppType = reader.IsDBNull(1) ? targetApp : reader.GetString(1),
                                    Type = reader.IsDBNull(2) ? "INFO" : reader.GetString(2).Trim().ToUpper(),
                                    Description = string.IsNullOrEmpty(timeStr) ? descStr : $"[{timeStr}] {descStr}"
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ViewBag.DbError = ex.Message;
            }

            ViewBag.AppName = targetApp;
            ViewBag.ErrorCount = errCount;
            ViewBag.WarningCount = warnCount;
            ViewBag.DebugCount = debugCount;
            ViewBag.InfoCount = infoCount;
            ViewBag.SearchQuery = search ?? "";
            ViewBag.SelectedLogType = logType ?? "All";
            ViewBag.FromTime = fromTime ?? "";
            ViewBag.ToTime = toTime ?? "";
            ViewBag.CurrentPage = page;
            ViewBag.PageSize = pageSize;
            ViewBag.TotalFilteredRecords = totalFilteredRecords;
            ViewBag.TotalPages = (int)Math.Ceiling((double)totalFilteredRecords / pageSize);

            return View("~/Views/Home/AppDashboard.cshtml", logs);
        }
    }
}