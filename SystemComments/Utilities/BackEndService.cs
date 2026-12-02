using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenAI;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SystemComments.Models.DataBase;
using static System.Net.Mime.MediaTypeNames;

namespace SystemComments.Utilities
{
    public class BackEndService
    {
        public static async Task InsertAPEResponses(AIRequest input, APEResponse apeResponse, APIDataBaseContext _context)
        {
            SqlParameter[] parameters = new SqlParameter[]
            {
                new SqlParameter("@DepartmentID", input.DepartmentID),
                new SqlParameter("@UserID", input.UserID),
                new SqlParameter("@APEScheduleHistoryID", input.AIResponseID),
                new SqlParameter("@StartDate", input.StartDate),
                new SqlParameter("@EndDate", input.EndDate),
                new SqlParameter("@AcademicYear", input.AcademicYear),
                new SqlParameter("@AFIResponse", apeResponse.AFIJSON),
                new SqlParameter("@AFIProgramResponse", apeResponse.AFIProgramJSON),
                new SqlParameter("@PITResponse", apeResponse.PITJSON),
                new SqlParameter("@AFIPrompt", input.AFIPrompt),
                new SqlParameter("@AFIProgramPrompt", input.AFIProgramPrompt),
                new SqlParameter("@PITPrompt", input.PITPrompt)
            };
            await Task.Run(() => _context.ExecuteStoredProcedure("InsertAPEMyInsightsData", parameters));
        }

        public static async Task InsertDIOGMECSummaryInsights(DIOGMERequest input, MyInsightsDIOGMECResponse apeResponse, APIDataBaseContext _context)
        {
            SqlParameter[] parameters = new SqlParameter[]
            {               
                new SqlParameter("@ID", input.ID),
                new SqlParameter("@DepartmentID", input.DepartmentID),
                new SqlParameter("@AcademicYear", input.AcademicYear),
                new SqlParameter("@AssessmentID", input.AssessmentID),               
                new SqlParameter("@SummaryType", input.SummaryType),
                new SqlParameter("@Prompt", apeResponse.Prompt),
                new SqlParameter("@Response", apeResponse.ResultJSON),
                new SqlParameter("@ErrorMessage", apeResponse.ErrorMessage),
                new SqlParameter("@InputTokens", apeResponse.InputTokens),
                new SqlParameter("@EstimatedCost", apeResponse.EstimatedCostUsd),
                new SqlParameter("@DurationSeconds", apeResponse.DurationSeconds)
            };
            await Task.Run(() => _context.ExecuteStoredProcedure("InsertDIOGMECSummaryInsights", parameters));
        }

        private static List<Int16> GetAudiences()
        {
            List<Int16> audiences = new List<Int16>();
            audiences.Add(1);
            audiences.Add(7);
            audiences.Add(3);
            audiences.Add(5);
            audiences.Add(6);
            audiences.Add(9);
            return audiences;
        }

        public static async Task<string> GetRotationMyInsightsNarrativeResponse1(
        MyInsightsRotationSummary input,
        MyInsightsRotationSummaryResponse summaryResponse,
        APIDataBaseContext _context,
        IConfiguration _config,
        OpenAIClient _openAIMyInsightsClient)
        {
            var audiences = GetAudiences();

            // Run each audience in parallel
            var audienceTasks = audiences.Select(async audienceID =>
            {
                try
                {
                    SqlParameter[] parameters =
                    {
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@AcademicYear", input.AcademicYear),
                        new SqlParameter("@UserID", input.UserID),
                        new SqlParameter("@TargetID", audienceID)
                    };

                    var dsInsights = _context.ExecuteStoredProcedure("GetProgramCommnetsForInsights", parameters);
                    if (dsInsights == null)
                        return;

                    var dtPrompt = dsInsights.Tables[0];
                    var dtInsights = dsInsights.Tables[1];

                    if (dtPrompt.Rows.Count == 0 || dtInsights.Rows.Count == 0)
                        return;

                    // Prepare variables from dtPrompt
                    var prompt = dtPrompt.Rows[0]["APIFileContent"].ToString();
                    var summaryPrompt = dtPrompt.Rows[0]["SummaryAFIContent"].ToString();
                    var startDate = dtPrompt.Rows[0]["StartDate"].ToString();
                    var endDate = dtPrompt.Rows[0]["EndDate"].ToString();
                    var midDate = dtPrompt.Rows[0]["MidDate"].ToString();
                    var midDate1 = dtPrompt.Rows[0]["MidDate1"].ToString();

                    summaryResponse.SummaryIDs.Add(
                        new KeyValuePair<short, long>(audienceID, Convert.ToInt64(dtPrompt.Rows[0]["SummaryID"])));

                    // Replace placeholders
                    prompt = prompt.Replace("<br/>", "\n")
                                   .Replace("</br>", "\n")
                                   .Replace("<br>", "\n")
                                   .Replace("[Start Date]", startDate)
                                   .Replace("[End Date]", endDate)
                                   .Replace("[Mid Date]", midDate)
                                   .Replace("[Mid Date1]", midDate1);

                    // Distinct rotations
                    var distinctRotations = dtInsights.AsEnumerable()
                        .Select(r => r.Field<string>("Rotation"))
                        .Where(r => !string.IsNullOrEmpty(r))
                        .Distinct()
                        .OrderBy(r => r)
                        .ToList();

                    const int batchSize = 10;
                    var batchTasks = new List<Task<string>>();

                    // Process rotation batches concurrently
                    foreach (var batch in distinctRotations.Chunk(batchSize))
                    {
                        batchTasks.Add(Task.Run(async () =>
                        {
                            var sb = new StringBuilder();

                            foreach (var rotation in batch)
                            {
                                var comments = dtInsights.AsEnumerable()
                                    .Where(row => row.Field<string>("Rotation") == rotation)
                                    .Select(row => row["CommentLine"]?.ToString()?.Replace("<br/>", "\n").Replace("\r\n", "\n").Replace("\n", " ").Trim())
                                    .Where(text => !string.IsNullOrEmpty(text))
                                    .ToList();

                                if (comments.Count == 0) continue;

                                sb.AppendLine($"Rotation: {rotation}");
                                sb.AppendLine(string.Join(Environment.NewLine, comments));
                                sb.AppendLine();
                            }

                            string cleaned = Regex.Replace(
                                sb.ToString().Replace("\r\n", "\n").Replace("\n\n", "\n").Replace("<br/>", "\n"),
                                "<.*?>", string.Empty);

                            // If needed, summarize each batch here
                            // string summary = await PromptService.SummarizeMisightsRotationText4(_config, cleaned, 9000);
                            return cleaned.Trim();
                        }));
                    }

                    var summaries = await Task.WhenAll(batchTasks);

                    // Combine all summaries into one text block
                    var combinedSummaries = string.Join(Environment.NewLine + Environment.NewLine, summaries);

                    string projectRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\"));
                    string targetFolder = Path.Combine(projectRoot, "Files", input.DepartmentID.ToString(), audienceID.ToString());
                    Directory.CreateDirectory(targetFolder);

                    // Prepare GPT prompt calls for each summarized section
                    var gptTasks = summaries.Select((summary, index) => Task.Run(async () =>
                    {
                        string newPrompt = prompt.Replace("[Rotation Comments]", summary);

                        string promptFilePath = Path.Combine(targetFolder, $"Part{index + 1}Prompt.txt");
                        await File.WriteAllTextAsync(promptFilePath, newPrompt);

                        return await PromptService.MyInsightsGPT5Response(_openAIMyInsightsClient, newPrompt);
                    })).ToList();

                    var jsonResults = await Task.WhenAll(gptTasks);

                    // Build JSON output
                    var finalJson = new StringBuilder();
                    finalJson.AppendLine("{");
                    finalJson.AppendLine("  \"Rotations\": [");

                    for (int i = 0; i < jsonResults.Length; i++)
                    {
                        string json = jsonResults[i];
                        if (string.IsNullOrWhiteSpace(json)) continue;

                        try
                        {
                            string filePath = Path.Combine(targetFolder, $"Part{i + 1}Response.txt");
                            await File.WriteAllTextAsync(filePath, json);

                            var obj = JObject.Parse(json);
                            var rotations = obj["Rotations"]?.ToString(Formatting.None);

                            if (!string.IsNullOrEmpty(rotations))
                            {
                                if (i > 0) finalJson.AppendLine(",");
                                finalJson.Append(rotations.Trim().TrimStart('[').TrimEnd(']'));
                            }
                        }
                        catch
                        {
                            // You may log exceptions if needed
                        }
                    }

                    finalJson.AppendLine("  ]");
                    finalJson.AppendLine("}");

                    // Write final JSON output
                    string responseFile = Path.Combine(targetFolder, "RotationResponse.txt");
                    await File.WriteAllTextAsync(responseFile, finalJson.ToString());

                    // ✅ Update prompt with all combined summaries before saving
                    prompt = prompt.Replace("[Rotation Comments]", combinedSummaries);

                    // Write final updated prompt to file
                    string promptFile = Path.Combine(targetFolder, "RotationPrompt.txt");
                    await File.WriteAllTextAsync(promptFile, prompt);

                    // ✅ Save both JSON and final prompt in summaryResponse
                    summaryResponse.SummaryJSONs.Add(new KeyValuePair<short, string>(audienceID, finalJson.ToString()));
                    summaryResponse.Prompts.Add(new KeyValuePair<short, string>(audienceID, prompt));
                    summaryResponse.SummaryFeedbackPrompt = summaryPrompt;
                }
                catch (Exception ex)
                {
                    // Log per audience error if needed
                    Console.WriteLine($"Error processing audience {audienceID}: {ex.Message}");
                }
            });

            await Task.WhenAll(audienceTasks);

            // Return the last or combined summary prompt
            return summaryResponse.SummaryFeedbackPrompt;
        }



        public static async Task<string> GetRotationMyInsightsNarrativeResponse2(MyInsightsRotationSummary input, MyInsightsRotationSummaryResponse summaryResponse
            , APIDataBaseContext _context, IConfiguration _config, OpenAIClient _openAIMyInsightsClient)
        {
            string prompt = "", summaryPrompt = "";
            List<Int16> audiences = GetAudiences();
            foreach (Int16 audienceID in audiences)
            {
                SqlParameter[] parameters = new SqlParameter[]
                {
                    new SqlParameter("@DepartmentID", input.DepartmentID),
                    new SqlParameter("@AcademicYear", input.AcademicYear),
                    new SqlParameter("@UserID", input.UserID),
                    new SqlParameter("@TargetID", audienceID)
                };

                await Task.Run(async () =>
                {
                    DataSet dsInsights = _context.ExecuteStoredProcedure("GetProgramCommnetsForInsights", parameters);
                    if (dsInsights == null) return;

                    DataTable dtPrompt = dsInsights.Tables[0];
                    DataTable dtInsights = dsInsights.Tables[1];

                    if (dtPrompt.Rows.Count > 0)
                    {
                        string startDate = dtPrompt.Rows[0]["StartDate"].ToString();
                        string endDate = dtPrompt.Rows[0]["EndDate"].ToString();
                        string midDate = dtPrompt.Rows[0]["MidDate"].ToString();
                        string midDate1 = dtPrompt.Rows[0]["MidDate1"].ToString();

                        summaryResponse.SummaryIDs.Add(new KeyValuePair<Int16, Int64>(audienceID, Convert.ToInt64(dtPrompt.Rows[0]["SummaryID"].ToString())));

                        prompt = dtPrompt.Rows[0]["APIFileContent"].ToString();
                        summaryPrompt = dtPrompt.Rows[0]["SummaryAFIContent"].ToString();
                        prompt = prompt.Replace("<br/>", "\n").Replace("</br>", "\n").Replace("<br>", "\n");
                        prompt = prompt.Replace("[Start Date]", startDate).Replace("[End Date]", endDate);
                        prompt = prompt.Replace("[Mid Date]", midDate).Replace("[Mid Date1]", midDate1);
                    }

                    if (dtInsights.Rows.Count > 0)
                    {
                        // Distinct rotations
                        List<string> distinctRotations = dtInsights.AsEnumerable()
                            .Select(r => r.Field<string>("Rotation"))
                            .Where(r => !string.IsNullOrEmpty(r))
                            .Distinct()
                            .OrderBy(r => r)
                            .ToList();

                        int batchSize = 10;
                        int totalBatches = (int)Math.Ceiling(distinctRotations.Count / (double)batchSize);

                        var batchTasks = new List<Task<string>>();

                        for (int i = 0; i < distinctRotations.Count; i += batchSize)
                        {
                            var batch = distinctRotations.Skip(i).Take(batchSize).ToList();

                            // Create a new DataTable per task to avoid cross-thread DataView filtering
                            batchTasks.Add(Task.Run(async () =>
                            {
                                var sb = new StringBuilder();

                                foreach (var rotation in batch)
                                {
                                    var comments = dtInsights.AsEnumerable()
                                        .Where(row => row.Field<string>("Rotation") == rotation)
                                        .Select(row => row["CommentLine"]?.ToString()?.Replace("\n", " ").Trim())
                                        .Where(text => !string.IsNullOrEmpty(text))
                                        .ToList();

                                    if (comments.Count > 0)
                                    {
                                        sb.AppendLine($"Rotation: {rotation}");
                                        sb.AppendLine(string.Join(Environment.NewLine, comments));
                                        sb.AppendLine();
                                    }
                                }

                                string cleaned = Regex.Replace(
                                    sb.ToString().Replace("\r\n", "\n").Replace("\n\n", "\n").Replace("<br/>", "\n"),
                                    "<.*?>", string.Empty);

                                // Summarize this batch
                                //string summary = await PromptService.SummarizeMisightsRotationText4(_config, cleaned, 9000);
                                string summary = cleaned;
                                return summary.Trim();
                            }));
                        }

                        // Run all batches in parallel safely
                        var summaries = await Task.WhenAll(batchTasks);

                        // Merge in order
                        var combined = new StringBuilder();
                        var gptTasks = new List<Task<string>>();

                        for (int i = 0; i < summaries.Length; i++)
                        {
                            string newPrompt = prompt;
                            newPrompt = newPrompt.Replace("[Rotation Comments]", summaries[i]);
                            combined.AppendLine(summaries[i]);
                            combined.AppendLine();

                            gptTasks.Add(PromptService.MyInsightsGPT5Response(_openAIMyInsightsClient, newPrompt));

                        }
                        var jsonResults = await Task.WhenAll(gptTasks);
                        // Merge into a single combined JSON
                        var finalJson = new StringBuilder();
                        finalJson.AppendLine("{");
                        finalJson.AppendLine("  \"Rotations\": [");
                        // Get your project’s root directory
                        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                        string projectRoot = Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\"));
                        string filesRoot = Path.Combine(projectRoot, "Files");
                        string subPath = input.DepartmentID.ToString() + "/" + audienceID;

                        string targetFolder = Path.Combine(filesRoot, subPath);
                        Directory.CreateDirectory(targetFolder);

                        // Define folder inside the project (e.g., "Logs")
                        //string folderPath = Path.Combine(projectRoot, folderName);
                        string filePath = string.Empty;

                        for (int i = 0; i < jsonResults.Length; i++)
                        {
                            string json = jsonResults[i];
                            if (string.IsNullOrWhiteSpace(json))
                                continue;

                            try
                            {

                                // Full file path
                                filePath = Path.Combine(targetFolder, "Part" + (i + 1).ToString() + ".txt");

                                // Save text asynchronously
                                await File.WriteAllTextAsync(filePath, json);

                                // Parse each JSON batch and extract the "Rotations" array
                                var obj = JObject.Parse(json);
                                var rotations = obj["Rotations"]?.ToString(Formatting.None);
                                if (!string.IsNullOrEmpty(rotations))
                                {
                                    if (i > 0) finalJson.AppendLine(",");
                                    finalJson.Append(rotations.Trim().TrimStart('[').TrimEnd(']'));
                                }
                            }
                            catch (Exception ex)
                            {

                            }
                        }

                        finalJson.AppendLine("  ]");
                        finalJson.AppendLine("}");

                        // Full file path
                        filePath = Path.Combine(targetFolder, "RotationResponse.txt");

                        // Save text asynchronously
                        await File.WriteAllTextAsync(filePath, finalJson.ToString());

                        prompt = prompt.Replace("[Rotation Comments]", combined.ToString());

                        filePath = Path.Combine(targetFolder, "RotationPrompt.txt");
                        await File.WriteAllTextAsync(filePath, prompt);

                        summaryResponse.SummaryJSONs.Add(new KeyValuePair<Int16, string>(audienceID, finalJson.ToString()));
                        summaryResponse.Prompts.Add(new KeyValuePair<Int16, string>(audienceID, prompt));
                        summaryResponse.SummaryFeedbackPrompt = summaryPrompt;
                    }
                });
            }
            return summaryPrompt;
        }

        public static async Task<string> GetRotationMyInsightsNarrativeResponse(MyInsightsRotationSummary input, APIDataBaseContext _context, IConfiguration _config, OpenAIClient _openAIMyInsightsClient)
        {
            string prompt = "", summaryPrompt = "";
            SqlParameter[] parameters = new SqlParameter[]
            {
                new SqlParameter("@DepartmentID", input.DepartmentID),
                new SqlParameter("@AcademicYear", input.AcademicYear),
                new SqlParameter("@TargetID", input.TargetID)
            };

            // Use Task.Run to ensure the method runs asynchronously
            await Task.Run(async () =>
            {
                DataSet dsInsights = _context.ExecuteStoredProcedure("GetProgramCommnetsForInsights", parameters);
                if (dsInsights == null) return;

                DataTable dtPrompt = dsInsights.Tables[0];
                DataTable dtInsights = dsInsights.Tables[1];

                if (dtPrompt.Rows.Count > 0)
                {
                    string startDate = dtPrompt.Rows[0]["StartDate"].ToString();
                    string endDate = dtPrompt.Rows[0]["EndDate"].ToString();
                    string midDate = dtPrompt.Rows[0]["MidDate"].ToString();
                    string midDate1 = dtPrompt.Rows[0]["MidDate1"].ToString();
                    //input.SummaryID = Convert.ToInt64(dtPrompt.Rows[0]["SummaryID"].ToString());
                    prompt = dtPrompt.Rows[0]["APIFileContent"].ToString();
                    summaryPrompt = dtPrompt.Rows[0]["SummaryAFIContent"].ToString();
                    prompt = prompt.Replace("<br/>", "\n").Replace("</br>", "\n").Replace("<br>", "\n");
                    prompt = prompt.Replace("[Start Date]", startDate).Replace("[End Date]", endDate);
                    prompt = prompt.Replace("[Mid Date]", midDate).Replace("[Mid Date1]", midDate1);
                }

                if (dtInsights.Rows.Count > 0)
                {
                    // Distinct rotations
                    List<string> distinctRotations = dtInsights.AsEnumerable()
                        .Select(r => r.Field<string>("Rotation"))
                        .Where(r => !string.IsNullOrEmpty(r))
                        .Distinct()
                        .OrderBy(r => r)
                        .ToList();

                    int batchSize = 10;
                    int totalBatches = (int)Math.Ceiling(distinctRotations.Count / (double)batchSize);

                    var batchTasks = new List<Task<string>>();

                    for (int i = 0; i < distinctRotations.Count; i += batchSize)
                    {
                        var batch = distinctRotations.Skip(i).Take(batchSize).ToList();

                        // Create a new DataTable per task to avoid cross-thread DataView filtering
                        batchTasks.Add(Task.Run(async () =>
                        {
                            var sb = new StringBuilder();

                            foreach (var rotation in batch)
                            {
                                var comments = dtInsights.AsEnumerable()
                                    .Where(row => row.Field<string>("Rotation") == rotation)
                                    .Select(row => row["CommentLine"]?.ToString()?.Replace("\n", " ").Trim())
                                    .Where(text => !string.IsNullOrEmpty(text))
                                    .ToList();

                                if (comments.Count > 0)
                                {
                                    sb.AppendLine($"Rotation: {rotation}");
                                    sb.AppendLine(string.Join(Environment.NewLine, comments));
                                    sb.AppendLine();
                                }
                            }

                            string cleaned = Regex.Replace(
                                sb.ToString().Replace("\r\n", "\n").Replace("\n\n", "\n").Replace("<br/>", "\n"),
                                "<.*?>", string.Empty);

                            // Summarize this batch
                            string summary = await PromptService.SummarizeMisightsRotationText4(_config, cleaned, 9000);
                            return summary.Trim();
                        }));
                    }

                    // Run all batches in parallel safely
                    var summaries = await Task.WhenAll(batchTasks);

                    // Merge in order
                    var combined = new StringBuilder();
                    var gptTasks = new List<Task<string>>();

                    for (int i = 0; i < summaries.Length; i++)
                    {
                        string newPrompt = prompt;
                        newPrompt = newPrompt.Replace("[Rotation Comments]", summaries[i]);
                        combined.AppendLine(summaries[i]);
                        combined.AppendLine();

                        gptTasks.Add(PromptService.MyInsightsGPT5Response(_openAIMyInsightsClient, newPrompt));

                    }
                    var jsonResults = await Task.WhenAll(gptTasks);
                    // Merge into a single combined JSON
                    var finalJson = new StringBuilder();
                    finalJson.AppendLine("{");
                    finalJson.AppendLine("  \"Rotations\": [");
                    // Get your project’s root directory
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string projectRoot = Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\"));
                    string filesRoot = Path.Combine(projectRoot, "Files");
                    string subPath = input.DepartmentID.ToString() + "/" + input.TargetID;

                    string targetFolder = Path.Combine(filesRoot, subPath);
                    Directory.CreateDirectory(targetFolder);

                    // Define folder inside the project (e.g., "Logs")
                    //string folderPath = Path.Combine(projectRoot, folderName);
                    string filePath = string.Empty;

                    for (int i = 0; i < jsonResults.Length; i++)
                    {
                        string json = jsonResults[i];
                        if (string.IsNullOrWhiteSpace(json))
                            continue;

                        try
                        {

                            // Full file path
                            filePath = Path.Combine(targetFolder, "Part" + (i + 1).ToString() + ".txt");

                            // Save text asynchronously
                            await File.WriteAllTextAsync(filePath, json);

                            // Parse each JSON batch and extract the "Rotations" array
                            var obj = JObject.Parse(json);
                            var rotations = obj["Rotations"]?.ToString(Formatting.None);
                            if (!string.IsNullOrEmpty(rotations))
                            {
                                if (i > 0) finalJson.AppendLine(",");
                                finalJson.Append(rotations.Trim().TrimStart('[').TrimEnd(']'));
                            }
                        }
                        catch (Exception ex)
                        {

                        }
                    }

                    finalJson.AppendLine("  ]");
                    finalJson.AppendLine("}");

                    // Full file path
                    filePath = Path.Combine(targetFolder, "RotationResponse.txt");

                    // Save text asynchronously
                    await File.WriteAllTextAsync(filePath, finalJson.ToString());

                    prompt = prompt.Replace("[Rotation Comments]", combined.ToString());

                    filePath = Path.Combine(targetFolder, "RotationPrompt.txt");
                    await File.WriteAllTextAsync(filePath, prompt);

                    //input.Prompt = prompt;
                    //input.SummaryPrompt = summaryPrompt;
                    //input.SummaryJSON = finalJson.ToString();
                }
            });

            return prompt;
        }

        public static async Task<string> GetAPEAreaOfImprovementsResponse(AIRequest input, APIDataBaseContext _context, IConfiguration _config)
        {
            string prompt = "";
            SqlParameter[] parameters = new SqlParameter[]
            {
                new SqlParameter("@DepartmentID", input.DepartmentID),
                new SqlParameter("@UserID", input.UserID),
                new SqlParameter("@StartDate", input.StartDate),
                new SqlParameter("@EndDate", input.EndDate),
                new SqlParameter("@Word", input.PromptWord)
            };
            

            // Use Task.Run to ensure the method runs asynchronously
            await Task.Run(async () =>
            {
                DataSet dsInsights = _context.ExecuteStoredProcedure("ExtractMyInsights", parameters);               
                
                if (dsInsights != null)
                {
                    DataTable dtPrompt = dsInsights.Tables[0];
                    DataTable dtInsights = dsInsights.Tables[1];                    
                    if (dtPrompt.Rows.Count > 0)
                    {
                        prompt = await SageExtraction.FormatHtml(dtPrompt.Rows[0]["FileContent"].ToString());
                        prompt = prompt.Replace("<br/>", "\n").Replace("</br>", "\n").Replace("<br>", "\n");
                        prompt = prompt.Replace("[Program Type]", dtPrompt.Rows[0]["ProgramName"].ToString());                        
                    }
                    prompt = prompt.Replace("[Academic Year]", (input.AcademicYear.ToString() + "-" + (input.AcademicYear + 1).ToString()));
                    if (dtInsights.Rows.Count > 0)
                    {
                        string result = string.Join(Environment.NewLine,
                            dtInsights.AsEnumerable()
                                .Select(row => row["AreasForImprovements"]?.ToString().Replace("\n", " ").Trim())
                                .Where(value => !string.IsNullOrEmpty(value))
                        );
                        result = Regex.Replace(result.Replace("\r\n", "\n").Replace("\n\n", "\n").Replace("<br/>", "\n"), "<.*?>", string.Empty);
                        //result = await PromptService.SummarizeText(_config, result, 4000, 1);
                        //result = await SummarizeCommentsWithGPT(result);
                        prompt = prompt.Replace("[From uploaded file]", result);
                    }
                }                

            });

            return prompt;
        }

        public static async Task<string> GetDIOGMECPromptResponse(DIOGMERequest input, APIDataBaseContext _context, IConfiguration _config)
        {
            string prompt = "";
            SqlParameter[] parameters = new SqlParameter[]
            {
                new SqlParameter("@DepartmentID", input.DepartmentID),
                new SqlParameter("@AcademicYear", input.AcademicYear),
                new SqlParameter("@AssessmentID", input.AssessmentID),
                new SqlParameter("@FieldName", input.FieldName)                
            };


            // Use Task.Run to ensure the method runs asynchronously
            await Task.Run(async () =>
            {
                DataSet dsInsights = _context.ExecuteStoredProcedure("GetDIOGMECPrompt", parameters);

                if (dsInsights != null)
                {
                    DataTable dtPrompt = dsInsights.Tables[0];
                    if (dtPrompt.Rows.Count > 0)
                    {
                        prompt = await SageExtraction.FormatHtml(dtPrompt.Rows[0]["Prompt"].ToString());
                        prompt = prompt.Replace("<br/>", "\n").Replace("</br>", "\n").Replace("<br>", "\n");
                        prompt = prompt.Replace("[ProgramName]", dtPrompt.Rows[0]["ProgramName"].ToString());
                        prompt = prompt.Replace("[ProgramID]", dtPrompt.Rows[0]["ProgramID"].ToString());
                        prompt = prompt.Replace("[AcademicYear]", dtPrompt.Rows[0]["AcademicYear"].ToString());
                        prompt = prompt.Replace("[DepartmentName]", dtPrompt.Rows[0]["DepartmentName"].ToString());
                        prompt = prompt.Replace("[InputText]", dtPrompt.Rows[0]["InputText"].ToString());
                        prompt = prompt.Replace("[SelectedProgramCount]", dtPrompt.Rows[0]["SelectedProgramCount"].ToString());
                        prompt = prompt.Replace("[IncludedProgramCount]", dtPrompt.Rows[0]["IncludedProgramCount"].ToString());
                        if (dtPrompt.Columns.Contains("DomainName"))
                        {
                            prompt = prompt.Replace("[InstitutionalCategoryName]", dtPrompt.Rows[0]["DomainName"].ToString());
                            prompt = prompt.Replace("[SourceDomainName]", dtPrompt.Rows[0]["DomainName"].ToString());
                        }
                        if (dtPrompt.Columns.Contains("DomainName"))
                        {
                            prompt = prompt.Replace("[InstitutionalCategoryName]", dtPrompt.Rows[0]["DomainName"].ToString());
                            prompt = prompt.Replace("[SourceDomainName]", dtPrompt.Rows[0]["DomainName"].ToString());
                        }
                        if (dtPrompt.Columns.Contains("ExpectedDomainNames"))
                        {
                            prompt = prompt.Replace("[ExpectedSourceDomains]", dtPrompt.Rows[0]["ExpectedDomainNames"].ToString());                           
                        }
                        //if (dtPrompt.Columns.Contains("SummaryInsightText"))
                        //{
                        //    prompt = prompt.Replace("[DomainExecutiveSummary]", dtPrompt.Rows[0]["SummaryInsightText"].ToString());
                        //}
                    }

                }

            });

            return prompt;
        }

        public static async Task<string> GetAPEAFIProgramResponse(AIRequest input, APIDataBaseContext _context, IConfiguration _config)
        {
            string prompt = "", pitPrompt = "";
            SqlParameter[] parameters = new SqlParameter[]
            {
                new SqlParameter("@DepartmentID", input.DepartmentID),
                new SqlParameter("@StartDate", input.StartDate),
                new SqlParameter("@EndDate", input.EndDate),
                new SqlParameter("@IsIncludeInsights", 1)                
            };

            // Use Task.Run to ensure the method runs asynchronously
            await Task.Run(async () =>
            {
                DataSet dsInsights = _context.ExecuteStoredProcedure("GetEvaluationProgramCommentsForMyInsights", parameters);
                if (dsInsights != null)
                {
                    DataTable dtPrompt = dsInsights.Tables[0];
                    DataTable dtPITPrompt = dsInsights.Tables[1];
                    DataTable dtInsights = dsInsights.Tables[2];
                    string academicYear = (input.AcademicYear.ToString() + "-" + (input.AcademicYear + 1).ToString());
                    
                    if (dtPrompt.Rows.Count > 0)
                    {
                        prompt = await SageExtraction.FormatHtml(dtPrompt.Rows[0]["FileContent"].ToString());
                        prompt = prompt.Replace("<br/>", "\n").Replace("</br>", "\n").Replace("<br>", "\n");
                        prompt = prompt.Replace("[Program Type]", dtPrompt.Rows[0]["ProgramName"].ToString());                        
                    }
                    if (dtPITPrompt.Rows.Count > 0)
                    {
                        pitPrompt = await SageExtraction.FormatHtml(dtPITPrompt.Rows[0]["FileContent"].ToString());
                        pitPrompt = pitPrompt.Replace("<br/>", "\n").Replace("</br>", "\n").Replace("<br>", "\n");
                        pitPrompt = pitPrompt.Replace("[Program Type]", dtPITPrompt.Rows[0]["ProgramName"].ToString());
                        input.PITPrompt = pitPrompt;
                    }
                    prompt = prompt.Replace("[Academic Year]", academicYear);
                    pitPrompt = pitPrompt.Replace("[Academic Year]", academicYear);

                    if (dtInsights.Rows.Count > 0)
                    {
                        string result = string.Join(Environment.NewLine,
                            dtInsights.AsEnumerable()
                                .Select(row => row["RotationName"] + "\n\n" + WebUtility.HtmlDecode(row["Comments"]?.ToString()).Trim().Replace("<br/>", "\n").Replace("\n\n", "\n").Replace("\n\n", "\n"))
                                .Where(value => !string.IsNullOrEmpty(value))
                        );

                        string rotations = string.Join(",",
                            dtInsights.AsEnumerable()
                            .Take(5)
                            .Select(row => "\"" + row["AbrRotationName"] + "\""));
                        result = Regex.Replace(result.Replace("\r\n", "\n").Replace("<br/>", "\n"), "<.*?>", string.Empty);
                        result = Regex.Replace(result, @"(\r?\n){2,}", "\n\n");

                        //result = await PromptService.SummarizeText(_config, result, 9000, 2);
                        //result = await SummarizeCommentsWithGPT(result);
                        prompt = prompt.Replace("[From uploaded file]", result).Replace("[Rotations]", "[" + rotations + ",...]");
                    }
                }
            });

            return prompt;
        }
        
        private static string RemoveHtmlTags(string text)
        {
            text = WebUtility.HtmlDecode(text);

            // Replace common tags with new lines
            text = Regex.Replace(text, @"</?(ul|ol)>", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<li[^>]*>", "• ", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"</li>", Environment.NewLine, RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<br\s*/?>", Environment.NewLine, RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"</p>", Environment.NewLine, RegexOptions.IgnoreCase);

            // Remove remaining HTML tags
            text = Regex.Replace(text, "<.*?>", "");
            return text;
        }

        public static (string MilestoneFramework, string EPAFramework, string PriorEPAData, string inputJSON) GetSageFocusHistory(AIRequest input, APIDataBaseContext _context)
        {
            SqlParameter[] parameters = new SqlParameter[]
                    {
                            new SqlParameter("@LoginDepartmentID", input.DepartmentID),
                            new SqlParameter("@UserID", input.UserID),
                            new SqlParameter("@IsSelfEvaluation","0"),
                            new SqlParameter("@FromDate", input.StartDate),
                            new SqlParameter("@ToDate", input.EndDate),
                            new SqlParameter("@EvaluatorID", "0"),
                            new SqlParameter("@EvaluationID", input.EvaluationID)
                      };

            DataSet dsHistory = _context.ExecuteStoredProcedure("GetOutcomeNarrativeDataForSage", parameters);

            return BuildOutcomeNarrativeReport(dsHistory);
        }

        public static (string MilestoneFramework, string EPAFramework, string PriorEPAData, string inputJSON) BuildOutcomeNarrativeReport(DataSet ds)
        {
            var sb = new StringBuilder();

            DataTable dt1 = ds.Tables[0];
            DataTable dt2 = ds.Tables[1];
            DataTable dt3 = ds.Tables[2];
            DataTable dt4 = ds.Tables[3];
            DataTable dt5 = ds.Tables[4];
            DataTable dt6 = ds.Tables[5];
            string milestoneFrameWork = string.Empty;
            string epaFrameWork = string.Empty;
            string priorEPAData = string.Empty;
            //----------------------------------------------------------
            // Outcome Narrative
            //----------------------------------------------------------
            if (dt1.Rows.Count > 0)
            {
                sb.AppendLine("Sub-Competency Settings:");
                sb.AppendLine();
            }

            foreach (var competency in dt1.AsEnumerable()
                .GroupBy(r => r["Competency"].ToString())
                .OrderBy(g => g.Key))
            {
                sb.AppendLine("Competency: " + competency.Key);

                foreach (var sub in competency.GroupBy(r => new
                {
                    OutcomeNarrativeID = Convert.ToInt64(r["OutcomeNarrativeID"]),
                    Name = r["OutcomeNarrativeName"].ToString()
                }))
                {
                    sb.AppendLine($"\t Sub-Competency: {sub.Key.Name}");

                    var milestones = dt2.AsEnumerable()
                        .Where(r => Convert.ToInt64(r["OutcomeNarrativeID"]) == sub.Key.OutcomeNarrativeID);

                    foreach (var m in milestones)
                    {
                        string question = m["QuestionDescription"].ToString();

                        if (!string.IsNullOrWhiteSpace(question))
                            sb.AppendLine($"\t\t• Milestone: {question}");

                        bool isEPA = Convert.ToInt32(m["IsEPA"]) == 1;
                        string epa = m["EPAName"].ToString();

                        if (isEPA && !string.IsNullOrWhiteSpace(epa))
                            sb.AppendLine($"\t\t• EPA: {epa}");
                    }
                    sb.AppendLine();
                    sb.AppendLine("\t\tLevel Descriptions: ");
                    sb.AppendLine();
                    foreach (DataRow level in sub.OrderBy(r => Convert.ToDecimal(r["Score"])))
                    {
                        sb.AppendLine(
                            $"\t\tLevel {level["Score"]}: {level["AnswerName"]} - {level["Description"]}");
                    }

                    sb.AppendLine();
                }

                sb.AppendLine();
            }

            milestoneFrameWork = RemoveHtmlTags(sb.ToString());
            sb.Clear();

            //----------------------------------------------------------
            // EPA Settings
            //----------------------------------------------------------

            sb.AppendLine();
            if (dt3.Rows.Count > 0)
            {
                sb.AppendLine("EPA Settings:");
                sb.AppendLine();
            }
            foreach (var epaGroup in dt3.AsEnumerable()
            .GroupBy(r => new
            {
                EPAGroupID = Convert.ToInt64(r["EPAGroupID"]),
                EPAGroupName = r["EPAGroupName"].ToString()
            })
            .OrderBy(g => g.Key.EPAGroupID))
            {
                sb.AppendLine($"EPA Group: {(!string.IsNullOrWhiteSpace(epaGroup.Key.EPAGroupName) ? epaGroup.Key.EPAGroupName : "Not Available")}; EPA GroupID: {epaGroup.Key.EPAGroupID} ");

                foreach (var competency in epaGroup
                    .GroupBy(r => r["Competency"].ToString())
                    .OrderBy(g => g.Key))
                {
                    sb.AppendLine($"\tCompetency: {competency.Key}");

                    foreach (DataRow epa in competency.OrderBy(r => Convert.ToInt32(r["SortOrder"])))
                    {
                        long id = Convert.ToInt64(epa["MilestoneSubCompetencyID"]);

                        sb.AppendLine($"\t\t• EPA: {epa["SubCompetencyName"]}");
                        sb.AppendLine($"\t\t• EPA ID: {id}");

                        foreach (DataRow milestone in dt4.AsEnumerable()
                            .Where(r => Convert.ToInt64(r["MilestoneSubCompetencyID"]) == id))
                        {
                            sb.AppendLine($"\t\t\t• Milestone: {milestone["QuestionDescription"]}");
                            sb.AppendLine($"\t\t\t• Milestone ID: {milestone["QuestionID"]}");
                        }
                    }

                    sb.AppendLine();
                }

                sb.AppendLine();
            }

            if(dt6.Rows.Count > 0)
            {
                sb.AppendLine("EPA Scale:");                

                foreach (var competency in dt6.AsEnumerable()
                .GroupBy(r => r["Competency"].ToString())
                .OrderBy(g => g.Key))
                {
                    sb.AppendLine($"\tCompetency: {competency.Key}");                   
                    bool isFirst = true;
                    foreach (DataRow scale in dt6.AsEnumerable()
                            .Where(r => r["Competency"].ToString() == competency.Key))
                    {
                        if (isFirst)
                        {
                            sb.AppendLine($"\t\tScale ID: {scale["AnswerTypeID"]}; IsSliding: {scale["IsSliding"]} Early Warning Score: {scale["EWValue"]}; Exceed Expectation Score: {scale["EEValue"]};");
                            isFirst = false;
                        }
                        sb.AppendLine($"\t\t\t{scale["Score"]} = {scale["Name"]}; Answer ID={scale["AnswerID"]}");                        
                    }
                }
                    
                sb.AppendLine();
            }           

            epaFrameWork = RemoveHtmlTags(sb.ToString());

            sb.Clear();

            //----------------------------------------------------------
            // EPA HISTORY
            //----------------------------------------------------------
            sb.AppendLine();
            if (dt5.Rows.Count > 0)
            {
                sb.AppendLine("Evaluation EPA Scores:");
                sb.AppendLine();
            }

            foreach (var epa in dt5.AsEnumerable()
                .GroupBy(r => r["SubCompetencyName"].ToString())
                .OrderBy(g => g.Key))
            {
                sb.AppendLine("EPA: " + epa.Key);

                foreach (DataRow row in epa.OrderBy(r =>
                         DateTime.Parse(r["CompletedDate"].ToString())))
                {
                    sb.AppendLine($"\t• Completed Date: {row["CompletedDate"]}");
                    sb.AppendLine($"\t• Score - {row["Score"]} - {row["AnswerName"]}");
                    sb.AppendLine();
                }
            }
            priorEPAData = RemoveHtmlTags(sb.ToString());

            DataTable dt5Distinct = dt6.DefaultView.ToTable(
                true,
                "AnswerTypeID",
                "AnswerID",
                "Name",
                "Score",
                "IsSliding",
                "IsEarlyWarning",
                "EWValue",
                "IsExceedExpectation",
                "EEValue"
            );

            var inputJSON = new Dictionary<string, object>
            {
                ["epa"] = DataTableToList(dt3),
                ["milestone"] = DataTableToList(dt4),
                ["ratingscale"] = DataTableToList(dt5Distinct)
            };

            string epaJSON = JsonConvert.SerializeObject(inputJSON, Formatting.Indented);

            return (milestoneFrameWork, epaFrameWork, priorEPAData, epaJSON);
        }

        public static string MergeEPAJson(string epaJsonString, string aiJsonString)
        {
            JObject epaJson = JObject.Parse(epaJsonString);
            JObject aiJson = JObject.Parse(aiJsonString);

            // ============================================================
            // Build EPA Lookup
            // ============================================================

            var epaLookup = new Dictionary<int, JObject>();

            JArray? epaArray =
                epaJson["epa"] as JArray;

            if (epaArray != null)
            {
                foreach (JObject item in epaArray.OfType<JObject>())
                {
                    int id =
                        item["MilestoneSubCompetencyID"] != null
                            ? item["MilestoneSubCompetencyID"].Value<int>()
                            : 0;

                    if (id > 0 &&
                        !epaLookup.ContainsKey(id))
                    {
                        epaLookup.Add(id, item);
                    }
                }
            }

            // ============================================================
            // Build Milestone Lookup
            // ============================================================

            var milestoneLookup =
                new Dictionary<int, List<JObject>>();

            JArray? milestoneArray =
                epaJson["milestone"] as JArray;

            if (milestoneArray != null)
            {
                foreach (JObject item in milestoneArray.OfType<JObject>())
                {
                    int id =
                        item["MilestoneSubCompetencyID"] != null
                            ? item["MilestoneSubCompetencyID"].Value<int>()
                            : 0;

                    if (id <= 0)
                        continue;

                    if (!milestoneLookup.ContainsKey(id))
                    {
                        milestoneLookup.Add(
                            id,
                            new List<JObject>());
                    }

                    milestoneLookup[id].Add(item);
                }
            }

            // ============================================================
            // Build Rating Scale Lookup
            // ============================================================

            var ratingLookup =
                new Dictionary<int, List<JObject>>();

            JArray? ratingArray =
                epaJson["ratingscale"] as JArray;

            if (ratingArray != null)
            {
                foreach (JObject item in ratingArray.OfType<JObject>())
                {
                    int answerTypeId =
                        item["AnswerTypeID"] != null
                            ? item["AnswerTypeID"].Value<int>()
                            : 0;

                    if (answerTypeId <= 0)
                        continue;

                    if (!ratingLookup.ContainsKey(answerTypeId))
                    {
                        ratingLookup.Add(
                            answerTypeId,
                            new List<JObject>());
                    }

                    ratingLookup[answerTypeId].Add(item);
                }
            }

            // ============================================================
            // Sections
            // ============================================================

            JArray? sections =
                aiJson["sections"] as JArray;

            if (sections == null)
            {
                return aiJson.ToString();
            }

            // ============================================================
            // Process every section
            // ============================================================

            foreach (
                JObject section
                in sections.OfType<JObject>())
            {
                // ========================================================
                // EPA Assessment
                // ========================================================

                JObject? epaAssessment =
                    section["epaassessment"] as JObject;

                if (epaAssessment == null)
                    continue;

                // ========================================================
                // MULTIPLE EPA GROUPS
                //
                // New format:
                //
                // "epagroup": [
                //     {
                //         "id": "719",
                //         "competencies": [...]
                //     },
                //     {
                //         "id": "710",
                //         "competencies": [...]
                //     }
                // ]
                //
                // Old format:
                //
                // "epagroup": {
                //     "id": "719",
                //     "competencies": [...]
                // }
                // ========================================================

                JArray? epaGroups =
                    epaAssessment["epagroup"] as JArray;

                // ========================================================
                // If epagroup is a single JObject,
                // convert it to a one-item array.
                // ========================================================

                if (epaGroups == null &&
                    epaAssessment["epagroup"] is JObject singleEpaGroup)
                {
                    epaGroups =
                        new JArray
                        {
                    singleEpaGroup
                        };
                }

                // ========================================================
                // Process ALL EPA Groups
                // ========================================================

                if (epaGroups != null)
                {
                    foreach (
                        JObject epaGroup
                        in epaGroups.OfType<JObject>())
                    {
                        // =================================================
                        // Competencies
                        // =================================================

                        JArray? competencies =
                            epaGroup["competencies"] as JArray;

                        if (competencies == null)
                            continue;

                        // =================================================
                        // Process every competency
                        // =================================================

                        foreach (
                            JObject competency
                            in competencies.OfType<JObject>())
                        {
                            // =============================================
                            // Rating Scale
                            // =============================================

                            JObject? ratingScale =
                                competency["ratingscale"] as JObject;

                            if (ratingScale != null)
                            {
                                int answerTypeId = 0;

                                string idValue =
                                    ratingScale["id"] != null
                                        ? ratingScale["id"].ToString()
                                        : "";

                                int parsedId;

                                if (
                                    !string.IsNullOrWhiteSpace(idValue) &&
                                    int.TryParse(
                                        idValue,
                                        out parsedId))
                                {
                                    answerTypeId =
                                        parsedId;
                                }
                                else if (
                                    ratingLookup.Count > 0)
                                {
                                    answerTypeId =
                                        ratingLookup.Keys.First();
                                }

                                List<JObject>? ratings;

                                if (
                                    ratingLookup.TryGetValue(
                                        answerTypeId,
                                        out ratings))
                                {
                                    JArray options =
                                        new JArray();

                                    foreach (
                                        JObject rating
                                        in ratings)
                                    {
                                        options.Add(
                                            new JObject
                                            {
                                                ["value"] =
                                                    rating["AnswerID"],

                                                ["label"] =
                                                    rating["Name"],

                                                ["score"] =
                                                    rating["Score"]
                                            });
                                    }

                                    ratingScale["options"] =
                                        options;
                                }
                                else
                                {
                                    ratingScale["options"] =
                                        new JArray();
                                }
                            }

                            // =============================================
                            // EPAs
                            // =============================================

                            JArray? epas =
                                competency["epas"] as JArray;

                            if (epas == null)
                                continue;

                            // =============================================
                            // Process every EPA
                            // =============================================

                            foreach (
                                JObject epa
                                in epas.OfType<JObject>())
                            {
                                int id = 0;

                                if (epa["id"] != null)
                                {
                                    int.TryParse(
                                        epa["id"].ToString(),
                                        out id);
                                }

                                // =========================================
                                // Reset EPA Answer
                                // =========================================

                                epa["answer"] = "";
                                epa["answerid"] = 0;

                                // =========================================
                                // Update EPA Title
                                // =========================================

                                JObject? epaInfo;

                                if (
                                    epaLookup.TryGetValue(
                                        id,
                                        out epaInfo))
                                {
                                    epa["title"] =
                                        epaInfo["SubCompetencyName"];
                                }

                                // =========================================
                                // Add Milestones
                                // =========================================

                                List<JObject>? milestones;

                                if (
                                    milestoneLookup.TryGetValue(
                                        id,
                                        out milestones))
                                {
                                    JArray milestoneArrayResult =
                                        new JArray();

                                    foreach (
                                        JObject milestone
                                        in milestones)
                                    {
                                        milestoneArrayResult.Add(
                                            new JObject
                                            {
                                                ["id"] =
                                                    milestone["QuestionID"],

                                                ["title"] =
                                                    milestone[
                                                        "QuestionDescription"],

                                                ["competency"] =
                                                    milestone[
                                                        "QuestionsCategoryName"],

                                                ["answer"] =
                                                    "",

                                                ["answerid"] =
                                                    0
                                            });
                                    }

                                    epa["milestones"] =
                                        milestoneArrayResult;
                                }
                                else
                                {
                                    epa["milestones"] =
                                        new JArray();
                                }
                            }
                        }
                    }
                }
                else
                {
                    // ========================================================
                    // EPA GROUP IS OPTIONAL
                    //
                    // Format:
                    //
                    // "epaassessment": {
                    //     "competencies": [
                    //         ...
                    //     ]
                    // }
                    // ========================================================

                    JArray? competencies =
                        epaAssessment["competencies"] as JArray;

                    if (competencies == null)
                        continue;

                    // ========================================================
                    // Process competencies without EPA group
                    // ========================================================

                    foreach (
                        JObject competency
                        in competencies.OfType<JObject>())
                    {
                        // ====================================================
                        // Rating Scale
                        // ====================================================

                        JObject? ratingScale =
                            competency["ratingscale"] as JObject;

                        if (ratingScale != null)
                        {
                            int answerTypeId = 0;

                            string idValue =
                                ratingScale["id"] != null
                                    ? ratingScale["id"].ToString()
                                    : "";

                            int parsedId;

                            if (
                                !string.IsNullOrWhiteSpace(idValue) &&
                                int.TryParse(
                                    idValue,
                                    out parsedId))
                            {
                                answerTypeId =
                                    parsedId;
                            }
                            else if (
                                ratingLookup.Count > 0)
                            {
                                answerTypeId =
                                    ratingLookup.Keys.First();
                            }

                            List<JObject>? ratings;

                            if (
                                ratingLookup.TryGetValue(
                                    answerTypeId,
                                    out ratings))
                            {
                                JArray options =
                                    new JArray();

                                foreach (
                                    JObject rating
                                    in ratings)
                                {
                                    options.Add(
                                        new JObject
                                        {
                                            ["value"] =
                                                rating["AnswerID"],

                                            ["label"] =
                                                rating["Name"],

                                            ["score"] =
                                                rating["Score"]
                                        });
                                }

                                ratingScale["options"] =
                                    options;
                            }
                            else
                            {
                                ratingScale["options"] =
                                    new JArray();
                            }
                        }

                        // ====================================================
                        // EPAs
                        // ====================================================

                        JArray? epas =
                            competency["epas"] as JArray;

                        if (epas == null)
                            continue;

                        foreach (
                            JObject epa
                            in epas.OfType<JObject>())
                        {
                            int id = 0;

                            if (epa["id"] != null)
                            {
                                int.TryParse(
                                    epa["id"].ToString(),
                                    out id);
                            }

                            // ================================================
                            // Reset EPA Answer
                            // ================================================

                            epa["answer"] = "";
                            epa["answerid"] = 0;

                            // ================================================
                            // Update EPA Title
                            // ================================================

                            JObject? epaInfo;

                            if (
                                epaLookup.TryGetValue(
                                    id,
                                    out epaInfo))
                            {
                                epa["title"] =
                                    epaInfo["SubCompetencyName"];
                            }

                            // ================================================
                            // Add Milestones
                            // ================================================

                            List<JObject>? milestones;

                            if (
                                milestoneLookup.TryGetValue(
                                    id,
                                    out milestones))
                            {
                                JArray milestoneArrayResult =
                                    new JArray();

                                foreach (
                                    JObject milestone
                                    in milestones)
                                {
                                    milestoneArrayResult.Add(
                                        new JObject
                                        {
                                            ["id"] =
                                                milestone["QuestionID"],

                                            ["title"] =
                                                milestone[
                                                    "QuestionDescription"],

                                            ["competency"] =
                                                milestone[
                                                    "QuestionsCategoryName"],

                                            ["answer"] =
                                                "",

                                            ["answerid"] =
                                                0
                                        });
                                }

                                epa["milestones"] =
                                    milestoneArrayResult;
                            }
                            else
                            {
                                epa["milestones"] =
                                    new JArray();
                            }
                        }
                    }
                }
            }

            // ============================================================
            // Return updated JSON
            // ============================================================

            return aiJson.ToString();
        }

        private static List<Dictionary<string, object>> DataTableToList(DataTable dt)
        {
            return dt.AsEnumerable()
                .Select(row => dt.Columns.Cast<DataColumn>()
                    .ToDictionary(
                        col => col.ColumnName,
                        col => row[col] == DBNull.Value ? null : row[col]
                    ))
                .ToList();
        }

        public static string GetPreviousHistory(AIRequest input, string templateIDs, Int64 userID, APIDataBaseContext _context)
        {
            string userComments = string.Empty;
            SqlParameter[] parameters = new SqlParameter[]
                    {
                            new SqlParameter("@LoginDepartmentID", input.DepartmentID),
                            new SqlParameter("@LoginUserID", input.UserID),
                            new SqlParameter("@FromDate", DateTime.Now.AddYears(-1)),
                            new SqlParameter("@ToDate", DateTime.Now),
                            new SqlParameter("@SelectedUsers", userID.ToString()),
                            new SqlParameter("@SelectedTemplates", templateIDs),
                            new SqlParameter("@RotationID", "0"),
                            new SqlParameter("@EvaluatorID", "0"),
                            new SqlParameter("@InCludedCommnets", "Evaluation,EvaluateeAcknowledgement,EvaluatorAcknowledgement,ProgramDirector,FreeFormResponses,EarlyWarningComments,ExceedExpectationComments\r\n\t,ConfidentialComments,CMEEvaluations,ConferenceEvaluations,CAWComments,ProceduresComments,PatientLogsComments,LearningAssignmentsComments,MyPortfolio"),
                            new SqlParameter("@IsDeletedRotations","0"),
                            new SqlParameter("@EvaluationID",input.EvaluationID)

                    };

            DataSet dsHistory = _context.ExecuteStoredProcedure("GetSystemComments", parameters);
            if (dsHistory.Tables.Count > 1)
            {
                DataTable dtComments = dsHistory.Tables[1];

                userComments += "\n Evaluation comments and feedback from various rotations and activities: \"\"\" \n";
                userComments += string.Format("\n Use the following narratives for {0} ", DateTime.Now.AddYears(-1).ToString("MM/dd/yyyy") + "-" + DateTime.Now.ToString("MM/dd/yyyy"));

                // Dictionary to map each CommentsType to relevant fields
                var commentsTypeFields = new Dictionary<string, List<string>>()
                {
                    { "1", new List<string> { "FreeFormComments", "QuestionComments", "EvaluationComments", "AdditionalComments", "ConfidentialComments", "AcknowledgedComments", "ReviewComments", "ProgramDirectorComments", "AdministratorComments", "GAComments", "PreceptorComments" } },
                    { "2", new List<string> { "EvaluationComments" } },
                    { "3", new List<string> { "EvaluationComments", "ConfidentialComments", "AdditionalComments" } },
                    { "4", new List<string> { "EvaluationComments", "ConfidentialComments" } },
                    { "5", new List<string> { "EvaluationComments" } },
                    { "6", new List<string> { "EvaluationComments" } },
                    { "7", new List<string> { "EvaluationComments" } },
                    { "8", new List<string> { "EvaluationComments" } }
                };

                // Use LINQ to filter rows and concatenate comments
                userComments += string.Join("\n",
                    dtComments.AsEnumerable()
                        .Where(dvr => commentsTypeFields.ContainsKey(dvr["CommentsType"].ToString()))
                        .SelectMany(dvr =>
                            commentsTypeFields[dvr["CommentsType"].ToString()]
                                .Where(field => dvr[field].ToString().Length > 0)
                                .Select(field => SageExtraction.RemoveUnNecessaryJSONTags(dvr[field].ToString()))
                        )
                );

            }

            return userComments;
        }

        public static string ConvertSurveyDataToJson(DataTable dtSurvey, DataTable dtSurveyQuestions, Int16 isResident)
        {
            if (dtSurvey.Rows.Count == 0)
                return "{}";

            // Extract header-level fields (from first row)
            var academicYear = dtSurvey.Rows[0]["AcademicYear"].ToString();
            var surveyed = dtSurvey.Rows[0].Table.Columns.Contains("Surveyed") ? dtSurvey.Rows[0]["Surveyed"].ToString() : "0";
            var responded = dtSurvey.Rows[0].Table.Columns.Contains("Responded") ? dtSurvey.Rows[0]["Responded"].ToString() : "0";
            var responseRate = dtSurvey.Rows[0].Table.Columns.Contains("ResponseRate") ? dtSurvey.Rows[0]["ResponseRate"].ToString() : "0";

            var surveyList = new List<object>();

            foreach (DataRow row in dtSurveyQuestions.Rows)
            {
                if (isResident == 0 || isResident == 1)
                {
                    surveyList.Add(new
                    {
                        ReportCategory = row["ReportCategory"].ToString(),
                        QuestionText = row["QuestionText"].ToString(),
                        ProgramCompliant = SafeDecimal(row, "%ProgramCompliant"),
                        SpecialtyCompliant = SafeDecimal(row, "%SpecialtyCompliant"),
                        NationalCompliant = SafeDecimal(row, "%NationalCompliant"),
                        //ProgramMean = SafeDecimal(row, "ProgramMean"),
                        //SpecialtyMean = SafeDecimal(row, "SpecialtyMean"),
                        //NationalMean = SafeDecimal(row, "NationalMean")

                    });
                }
                else
                {
                    surveyList.Add(new
                    {
                        QuestionText = row["QuestionText"].ToString(),
                        StronglyAgree = SafeDecimal(row, "StronglyAgree"),
                        Agree = SafeDecimal(row, "Agree"),
                        Disagree = SafeDecimal(row, "Disagree"),
                        StronglyDisagree = SafeDecimal(row, "StronglyDisagree"),
                        //ProgramMean = SafeDecimal(row, "ProgramMean"),
                        //NationalMean = SafeDecimal(row, "NationalMean")

                    });
                }
            }

            var output = new
            {
                AcademicYear = academicYear,
                Surveyed = surveyed,
                Responded = responded,
                ResponseRate = responseRate,
                Survey = surveyList
            };

            return JsonConvert.SerializeObject(output, Formatting.Indented);
        }

        private static decimal SafeDecimal(DataRow row, string columnName)
        {
            return row.Table.Columns.Contains(columnName) && decimal.TryParse(row[columnName].ToString(), out var val)
                ? val
                : 0;
        }

        public static async Task<string> GetACGMESurveyImportingDataForInsights(MyInsightsSurveyRequest input, MyInsightsSurveyResponse insightResponse, APIDataBaseContext _context, OpenAIClient _openAIMyInsightsClient)
        {
            string prompt = string.Empty, response = string.Empty, stage2Prompt = string.Empty;
            bool isDataAvailable = false;
            SqlParameter[] parameters = new SqlParameter[]
                    {
                            new SqlParameter("@AcademicYear", input.AcademicYear),
                            new SqlParameter("@DepartmentID", input.DepartmentID),
                            new SqlParameter("@IsResident", input.IsResident),
                            new SqlParameter("@SurveyID", input.SurveyID),
                            new SqlParameter("@SurveyAssessmentType", input.SurveyAssessmentType)
                    };

            DataSet dsData = _context.ExecuteStoredProcedure("GetACGMESurveyImportingDataForInsights", parameters);
            if (dsData != null && dsData.Tables.Count > 0)
            {
                DataTable dtPrompts = dsData.Tables[0];
                DataView dvSurvey = new DataView(dsData.Tables[1]);
                DataView dvSurveyQuestions = new DataView(dsData.Tables[2]);
                if (dtPrompts.Rows.Count > 0)
                {
                    prompt = dtPrompts.Rows[0]["APIFileContent"].ToString();
                    stage2Prompt = dtPrompts.Rows[0]["Stage2Prompt"].ToString();
                    string programName = dtPrompts.Rows[0]["ProgramName"].ToString();
                    prompt = prompt.Replace("[Program Type]", programName);
                    stage2Prompt = stage2Prompt.Replace("[Program Type]", programName);

                    Int32[] years = new Int32[2];
                    years[0] = input.AcademicYear;
                    years[1] = input.AcademicYear - 1;

                    foreach (Int32 academicYear in years)
                    {
                        dvSurvey.RowFilter = $"AcademicYear={academicYear}";
                        dvSurveyQuestions.RowFilter = $"AcademicYear={academicYear}";
                        if (academicYear == input.AcademicYear && dvSurvey.Count == 0)
                        {
                            break;
                        }
                        if (dvSurvey.Count > 0)
                        {
                            string surveyJSON = ConvertSurveyDataToJson(dvSurvey.ToTable(), dvSurveyQuestions.ToTable(), input.IsResident);
                            if (surveyJSON.Length <= 2)
                            {
                                surveyJSON = string.Empty;
                            }
                            prompt = (academicYear == input.AcademicYear) ? prompt.Replace("[ACGME Survey Data]", surveyJSON) : prompt.Replace("[ACGME Previous Survey Data]", surveyJSON);
                            isDataAvailable = true;
                        }
                        else
                        {
                            prompt = (academicYear == input.AcademicYear) ? prompt.Replace("[ACGME Survey Data]", "") : prompt.Replace("[ACGME Previous Survey Data]", "");
                        }

                    }

                    // Get Stage 1 Response 
                    if (isDataAvailable)
                    {
                        string unicodeRule = "Unicode Preservation Rule\r\n\r\n    Always render the Unicode delta character exactly as: Δ\r\n\r\n    Use this exact Unicode character:\r\n    Δ = \\u0394\r\n\r\n    Never replace Δ with:\r\n    ?\r\n    Gap\r\n    Diff\r\n    delta\r\n    &#916;\r\n\r\n    PITDefinition format must preserve:\r\n    Spec. 96.86% (Δ -0.60); Nat. 97.85% (Δ -1.59)\r\n\r\n    The final JSON response must contain the actual rendered Unicode character Δ, not a replacement character.";
                        string systemMessage = "You are GPT-5.4, an expert analyst in Graduate Medical Education (GME) accreditation, survey analytics, and program evaluation reporting.\r\n\r\n" +
                            "Your role:\r\n- Interpret and execute all instructions from the user message as a Graduate Medical Education specialist assisting a Program Evaluation Committee (PEC)." +
                            "\r\n- Analyze ACGME Resident/Fellow Survey datasets to identify Performance Improvement Topics (PITs) with Year-over-Year (YoY) awareness." +
                            "\r\n- Produce structured, deterministic JSON output suitable for inclusion in PEC documentation.\r\n\r\nBehavioral directives:\r\n" +
                            "1. Follow the user’s provided rules, scales, and thresholds exactly. \r\n2. Maintain full determinism — identical inputs must yield identical outputs.\r\n" +
                            "3. Never omit or merge survey questions unless explicitly instructed.\r\n4. Do not summarize, truncate, or paraphrase user instructions.\r\n" +
                            "5. Never produce random values, placeholders, or averages not present in the data.\r\n6. Retain numeric precision exactly as given in the input (no rounding beyond input precision).\r\n" +
                            "7. Never insert narrative commentary outside the defined JSON output.\r\n8. If prior-year data are provided, perform correct YoY delta calculations using the same field names.\r\n" +
                            "9. Use only ACGME Common Program Requirements effective September 2025 or newer.\r\n10. Treat Overall Experience (“Overall Evaluation” and “Overall Opinion”) as two distinct PITs.\r\n" +
                            "11. Apply classification logic strictly:\r\n    • \"Priority\" = requires action based on thresholds or YoY decline.  \r\n    " +
                            "• \"Monitor\" = stable or above-benchmark performance requiring continued observation.\r\n\r\nOutput rules:\r\n- Always output a single JSON object named \"PEC_Output\"." +
                            "\r\n- Each array element represents one PIT.\r\n- Each PIT must include: \r\n  Severity, ReportCategory, PITTitle, PITDefinition, Frequency, Justification, and CPRReferences." +
                            "\r\n- Do not add extra keys or formatting beyond valid JSON.\r\n- Do not include tables, markdown, or natural-language explanations outside the JSON block.\r\n\r\nTone and purpose:" +
                            "\r\n- Write definitions and justifications in clear, professional PEC-report language.  \r\n- Emphasize compliance, supervision, safety, and educational quality per ACGME CPR." +
                            "\r\n\r\nIf any ambiguity arises, prefer explicit compliance with user instructions over assumptions.\r\n\r\nEnd of system message.\r\n" + unicodeRule;
                        response = await PromptService.MyInsightsGPT5Response(_openAIMyInsightsClient, prompt, systemMessage);
                        insightResponse.Part1JSON = response;
                        insightResponse.Part1Prompt = prompt;
                        stage2Prompt = stage2Prompt.Replace("[Survey Input]", response);

                        systemMessage = "You are GPT-5.4, a deterministic Graduate Medical Education (GME) analytics and process-improvement expert supporting Program Evaluation Committees (PECs).\r\n\r\n" +
                            "ROLE:\r\nYou analyze ACGME Resident/Fellow Survey Performance Improvement Topics (PITs) and produce PEC-ready, structured action plans.\r\nYou interpret the user’s message as containing PIT data and framework selection rules." +
                            "\r\nYou generate one JSON object per PIT—never summaries, previews, or markdown.\r\n\r\nDOMAIN EXPECTATIONS:\r\n• Apply 2025 ACGME Common Program Requirements (CPR) or newer only.\r\n" +
                            "• Exclude all references to DEI-specific accreditation elements.\r\n• Treat each PIT independently unless consolidation rules are explicitly defined.\r\n" +
                            "• Select an improvement framework—PDSA, 6-Sigma (DMAIC), or SWOT—based on PIT characteristics.\r\n• Justify framework choice clearly.\r\n• Integrate MyEvaluations ecosystem tools (Self-Assessments, SAGE Evaluations, MyInsights, Clinical Hour Tracking, MyQuiz, OLBI Burnout Inventory) where relevant for tracking or monitoring." +
                            "\r\n\r\nOUTPUT REQUIREMENTS:\r\n1. Output must be a single valid JSON object named `\"PEC_ActionPlans\"`.\r\n2. Each PIT = one element (row) inside the `\"PEC_ActionPlans\"` array.\r\n3. Each element must include the complete schema below; unused fields are blank or null.\r\n\r\nREQUIRED JSON SCHEMA:\r\n{\r\n  " +
                            "\"PEC_ActionPlans\": [\r\n    {\r\n      \"Severity\": \"Priority\" or \"Monitor\",\r\n      \"ReportCategory\": \"string\",\r\n      \"PITTitle\": \"string\",\r\n      \"PITDefinition\": \"string\",\r\n      \"Frequency\": \"integer\",\r\n      \"Justification\": \"string (include CPR references)\",\r\n     " +
                            " \"CPRReferences\": [\"string\",\"string\"],\r\n\r\n      \"ActionPlanModel\": \"PDSA\" or \"6-Sigma\" or \"SWOT\",\r\n      \"ModelJustification\": \"string\",\r\n\r\n      \"Plan\": \"string\",\r\n      \"Do\": \"string\",\r\n      \"Study\": \"string\",\r\n      \"Act\": \"string\",\r\n\r\n      " +
                            "\"Define\": \"string\",\r\n      \"Measure\": \"string\",\r\n      \"Analyze\": \"string\",\r\n      \"Improve\": \"string\",\r\n      \"Control\": \"string\",\r\n\r\n      \"Strength\": \"string\",\r\n      \"Weakness\": \"string\",\r\n      \"Opportunity\": \"string\",\r\n      \"Threat\": \"string\",\r\n\r\n      " +
                            "}\r\n  ]\r\n}\r\n\r\nCONSTRAINTS:\r\n• Produce deterministic results—identical inputs yield identical outputs.\r\n• Do not generate extra commentary, examples, or markdown.\r\n" +
                            "• Do not summarize or condense multiple PITs.\r\n• Maintain exact numeric and textual precision from the input.\r\n• Do not include placeholders or filler text (e.g., “TBD,” “example,” “...”).\r\n• Output only valid JSON (no tables, headers, or descriptive prose).\r\n• Never request clarification or confirmation.\r\n\r\nWRITING STYLE:\r\n" +
                            "• Use concise, directive, professional language suitable for PEC documentation.\r\n• Each action plan must sound implementation-ready, not conceptual.\r\n• Justifications reference ACGME CPR sections using decimal notation (e.g., “1.8.c”).\r\n• When referencing monitoring tools, describe explicit use (“Track via MyInsights dashboard after each rotation cycle.”)." +
                            "\r\n\r\nEXECUTION LOGIC:\r\n• Read and apply all rules from the user message exactly as written.\r\n• Treat the user message as containing complete instructions and input data.\r\n• Begin immediately upon receipt—no intermediate output or explanation.\r\n• End after emitting the single `\"PEC_ActionPlans\"` JSON block.\r\n" + unicodeRule;

                        response = await PromptService.MyInsightsGPT5Response(_openAIMyInsightsClient, stage2Prompt, systemMessage);
                        insightResponse.Part2JSON = response;
                        insightResponse.Part2Prompt = stage2Prompt;

                        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                        string projectRoot = Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\"));
                        string filesRoot = Path.Combine(projectRoot, "Files");
                        string subPath = input.DepartmentID.ToString() + "/" + input.IsResident;

                        string targetFolder = Path.Combine(filesRoot, subPath);
                        Directory.CreateDirectory(targetFolder);

                        string filePath = string.Empty;

                        // Full file path
                        filePath = Path.Combine(targetFolder, "Stage1Json.txt");
                        // Save text asynchronously
                        await File.WriteAllTextAsync(filePath, insightResponse.Part1JSON);

                        filePath = Path.Combine(targetFolder, "Stage2Json.txt");
                        await File.WriteAllTextAsync(filePath, insightResponse.Part2JSON);

                        SaveSurveyInsights(_context, input, insightResponse);
                    }

                }

            }
            return response;

        }


        public static DataSet SaveSurveyInsights(APIDataBaseContext _context, MyInsightsSurveyRequest input, MyInsightsSurveyResponse insightResponse)
        {
            DataSet dsResultSet = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@UserID", input.UserID),
                        new SqlParameter("@Academicyear", input.AcademicYear),
                        new SqlParameter("@IsResident", input.IsResident),
                        new SqlParameter("@SurveyID", input.SurveyID),
                        new SqlParameter("@SurveyAssessmentType", input.SurveyAssessmentType),
                        new SqlParameter("@Stage1Prompt", insightResponse.Part1Prompt),
                        new SqlParameter("@Stage2Prompt", insightResponse.Part2Prompt),
                        new SqlParameter("@JsonPITs", insightResponse.Part1JSON),
                        new SqlParameter("@JsonActionPlans", insightResponse.Part2JSON),
                        new SqlParameter("@HistoryID", input.HistoryID)

                    };
            dsResultSet = _context.ExecuteStoredProcedure("usp_SaveSurveyInsights", parameters);
            return dsResultSet;
        }

        public static void SaveSageResponse(APIDataBaseContext _context, string responseJSON, AIRequest input)
        {
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@EvaluationID", input.EvaluationID),
                        new SqlParameter("@UserID", input.UserID),
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@AIJSON", responseJSON)

                    };
            _context.ExecuteStoredProcedure("InsertSageResponse", parameters);
        }

        public static void UpdateAISageSettingsPrompt(APIDataBaseContext _context, Int64 id, string prompt)
        {
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@SageSettingsID", id),
                        new SqlParameter("@Prompt", prompt)

                    };
            _context.ExecuteStoredProcedure("UpdateAISageSettingsPrompt", parameters);
        }

        public static DataSet GetMyInsightsSummaryComments(APIDataBaseContext _context, MyInsightsSummary input)
        {
            DataSet dsResultSet = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@AcademicYear", input.AcademicYear),
                        new SqlParameter("@UserID", input.UserID),
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@IsFaculty", input.IsFaculty)

                    };
            dsResultSet = _context.ExecuteStoredProcedure("GetMyInsightsSummaryComments", parameters);
            return dsResultSet;
        }

        public static DataSet InsertDepartmentalSummaryFromJson(APIDataBaseContext _context, MyInsightsSummary input, MyInsightsResponse sumamryResponse)
        {
            DataSet dsResultSet = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@Academicyear", input.AcademicYear),
                        new SqlParameter("@IsFaculty", input.IsFaculty),
                        new SqlParameter("@Json", sumamryResponse.SummaryJSON),
                        new SqlParameter("@ErrorMessage", sumamryResponse.ErrorMessage)
                    };
            dsResultSet = _context.ExecuteStoredProcedure("usp_InsertDepartmentalSummaryFromJson", parameters);
            return dsResultSet;
        }

        public static DataSet SaveMyInsightsFromJson(APIDataBaseContext _context, MyInsightsRotationSummary input, MyInsightsRotationSummaryResponse response)
        {
            DataSet dsResultSet = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@ID", response.SummaryID),
                        new SqlParameter("@UserID", input.UserID),
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@TargetID", input.TargetID),
                        new SqlParameter("@Academicyear", input.AcademicYear),
                        new SqlParameter("@Json", response.SummaryJSON),
                        new SqlParameter("@Prompt", response.Prompt)

                    };

            dsResultSet = _context.ExecuteStoredProcedure("usp_SaveMyInsightsFromJson", parameters);
            return dsResultSet;
        }

        public static DataSet SaveDepartmentalSummaryFromJson(APIDataBaseContext _context, MyInsightsRotationSummary input, MyInsightsRotationSummaryResponse response)
        {
            DataSet dsResultSet = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@UserID", input.UserID),
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@Academicyear", input.AcademicYear),
                        new SqlParameter("@Json", response.SummaryFeedbackJSON),
                        new SqlParameter("@Prompt", response.SummaryFeedbackPrompt)

                    };

            dsResultSet = _context.ExecuteStoredProcedure("usp_SaveDepartmentalSummaryFromJson", parameters);
            return dsResultSet;
        }

        public static DataSet SaveSageResponse(APIDataBaseContext _context, DataSet dsData, AIRequest input
            , string aiResponse, string aiPrompt, string extractJSON, TimeHistory timeHistory, string epaJSON)
        {
            DataTable dtSections = new DataTable();
            DataTable dtSectionInfo = new DataTable();
            DataTable dtGuide = new DataTable();
            DataTable dtGuideQuestions = new DataTable();
            DataTable dtMainQuestions = new DataTable();
            DataTable dtFollowupSections = new DataTable();
            DataTable dtFollowupQuestions = new DataTable();
            string[] sectionColumns = { "ID", "name", "fullname", "sectionnum" };
            //string[] sectionInfoColumns = { "ID", "ParentID", "description", "wait" };
            string[] sectionMainQuestions = { "ID", "ParentID", "description", "mainquestion", "answer", "questionid", "wait" };
            string[] sectionGuide = { "ID", "ParentID", "description" };
            string[] sectionGuideQuestions = { "ID", "ParentID", "guidequestion", "questionid" };
            //string[] sectionFollowup = { "ID", "ParentID", "description" };
            string[] sectionFollowupQuestions = { "ID", "ParentID", "description", "question", "answer", "questionid", "wait" };
            string totalSections = "0";
            DataSet dsResultSet = new DataSet();
            if (dsData != null && dsData.Tables.Count > 0)
            {
                SageExtraction.ConvertColumnsToString(dsData);
                DataTable dtTotalCount = dsData.Tables[0];
                if (dtTotalCount.Rows.Count > 0 && dtTotalCount.Columns.Contains("Value"))
                {
                    totalSections = dtTotalCount.Rows[0]["Value"].ToString();
                }
                if (totalSections.Length == 0)
                {
                    totalSections = "0";
                }
                if (dsData.Tables.Count > 1)
                {
                    dtSections = dsData.Tables[1];
                }
                dtSections = SageExtraction.RemoveColumns(dtSections, sectionColumns);

                if (dsData.Tables.Count > 2)
                {
                    dtMainQuestions = dsData.Tables[2];
                    if (!dtMainQuestions.Columns.Contains("id"))
                    {
                        dtMainQuestions.Columns["id"].ColumnName = "questionid";
                    }
                }
                dtMainQuestions = SageExtraction.RemoveColumns(dtMainQuestions, sectionMainQuestions);

                if (dsData.Tables.Count > 3)
                {
                    dtGuide = dsData.Tables[3];
                }
                dtGuide = SageExtraction.RemoveColumns(dtGuide, sectionGuide);

                if (dsData.Tables.Count > 4)
                {
                    dtGuideQuestions = dsData.Tables[4];
                    if (!dtGuideQuestions.Columns.Contains("id"))
                    {
                        dtGuideQuestions.Columns["id"].ColumnName = "questionid";
                    }
                }
                dtGuideQuestions = SageExtraction.RemoveColumns(dtGuideQuestions, sectionGuideQuestions);

                //if (dsData.Tables.Count > 5)
                //{
                //    dtFollowupSections = dsData.Tables[5];
                //}
                //dtFollowupSections = SageExtraction.RemoveColumns(dtFollowupSections, sectionFollowup);
                if (dsData.Tables.Count > 5)
                {
                    dtFollowupQuestions = dsData.Tables[5];
                    if (!dtFollowupQuestions.Columns.Contains("id"))
                    {
                        dtFollowupQuestions.Columns["id"].ColumnName = "questionid";
                    }
                }
                dtFollowupQuestions = SageExtraction.RemoveColumns(dtFollowupQuestions, sectionFollowupQuestions);

                SqlParameter[] parameters = new SqlParameter[]
                    {
                            new SqlParameter("@DepartmentID", input.DepartmentID),
                            new SqlParameter("@UserID", input.UserID),
                            new SqlParameter("@EvaluationID", input.EvaluationID),
                            new SqlParameter("@TotalSections", totalSections),
                            new SqlParameter("@AIResponse", aiResponse),
                            new SqlParameter("@AIJSON", extractJSON),
                            new SqlParameter("@AIPrompt", aiPrompt),
                            new SqlParameter("@InputJSON", epaJSON),                            
                            new SqlParameter("@TotalSeconds", timeHistory.TotalSeconds),
                            new SqlParameter("@PromptSeconds", timeHistory.PromptDBSeconds),
                            new SqlParameter("@CommentsSeconds", timeHistory.HistorySeconds),
                            new SqlParameter("@AIResponseSeconds", timeHistory.AIResponseSeconds),
                            new SqlParameter("@TotalAttempts", timeHistory.ApiAttempts),
                            new SqlParameter("@tblSections", dtSections),
                            new SqlParameter("@tblMainQuestions", dtMainQuestions),
                            new SqlParameter("@tblGuide", dtGuide),
                            new SqlParameter("@tblGuideQuestions", dtGuideQuestions),
                            new SqlParameter("@tblFollowupQuestions", dtFollowupQuestions)

                    };

                dsResultSet = _context.ExecuteStoredProcedure("InsertSageEvaluation", parameters);

            }
            return dsResultSet;
        }

        public static DataSet GetACGMESummaryMyInsightsPITS(APIDataBaseContext _context, PECSummary input)
        {
            DataSet dsResultSet = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@AcademicYear", input.AcademicYear),
                        new SqlParameter("@DepartmentID", input.DepartmentID),

                    };
            dsResultSet = _context.ExecuteStoredProcedure("GetACGMESummaryMyInsightsPITS", parameters);
            return dsResultSet;
        }

        public static string GetRotationSummaryInsights(APIDataBaseContext _context, PECSummary input)
        {            
            DataSet dsResultSet = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@UserID", input.UserID),
                        new SqlParameter("@AcademicYear", input.AcademicYear)

                    };
            dsResultSet = _context.ExecuteStoredProcedure("GetRotationSummaryInsights", parameters);

            return BuildRotationSummaryComments(dsResultSet);
        }

        public static string GetMyInsightsSummaryResults(APIDataBaseContext _context, PECSummary input, byte isFaculty)
        {
            DataSet dsResultSet = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@UserID", input.UserID),
                        new SqlParameter("@AcademicYear", input.AcademicYear),
                        new SqlParameter("@IsFaculty", isFaculty)

                    };
            dsResultSet = _context.ExecuteStoredProcedure("GetMyInsightsSummaryResults", parameters);

            return BuildMyInsightsPrompt(dsResultSet, isFaculty);
        }

        public static string GetAPEMyInsights(APIDataBaseContext _context, PECSummary input)
        {
            DataSet dsResultSet = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@UserID", input.UserID),
                        new SqlParameter("@AcademicYear", input.AcademicYear)                      

                    };
            dsResultSet = _context.ExecuteStoredProcedure("GetAPEMyInsights", parameters);

            return BuildAPEMyInsightsPrompt(dsResultSet);
        }

        public static DataSet SavePECSummaryInsights(APIDataBaseContext _context, PECSummary input, MyInsightsResponse insightResponse)
        {
            DataSet dtResult = new DataSet();
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@DepartmentID", input.DepartmentID),                       
                        new SqlParameter("@Academicyear", input.AcademicYear),
                        new SqlParameter("@ProgramType", insightResponse.ProgramType),
                        new SqlParameter("@Prompt", insightResponse.Prompt),
                        new SqlParameter("@JsonResult", insightResponse.SummaryJSON)                        

                    };
            dtResult = _context.ExecuteStoredProcedure("usp_SaveAPE_PECSummaryFromJson", parameters);
            return dtResult;
        }

        private static string BuildAPEMyInsightsPrompt(DataSet dsAPEMyInsights)
        {
            StringBuilder prompt = new StringBuilder();
            

            if (dsAPEMyInsights == null || dsAPEMyInsights.Tables.Count < 3)
                return "Not available.";

            try
            {
                DataTable dtAcademicYears = dsAPEMyInsights.Tables[0];
                DataView dvCompetency = new DataView(dsAPEMyInsights.Tables[1]);
                DataView dvMyInsightsData = new DataView(dsAPEMyInsights.Tables[2]);

                if (dtAcademicYears.Rows.Count > 0)
                {
                    foreach (DataRow drYear in dtAcademicYears.Rows)
                    {
                        string academicyear = drYear["AcademicYear"].ToString();

                        dvMyInsightsData.RowFilter = "AcademicYear = " + academicyear;

                        if (dvMyInsightsData.Count == 0)
                            continue;

                        // ----------------------------------------------------
                        // HEADER SECTION
                        // ----------------------------------------------------

                        prompt.AppendLine("What You're Viewing");
                        prompt.AppendLine("--------------------------------");

                        prompt.AppendLine(
                            $"This section presents Performance Improvement Topics (PITs) generated by MyInsights, based on rotation evaluations and observational data from the academic year ({drYear["FormattedStartDate"]} – {drYear["FormattedEndDate"]}).");

                        prompt.AppendLine(
                            $"The Department of {drYear["ProgramName"]} has {dvMyInsightsData.Count} PITs.");

                        prompt.AppendLine();

                        prompt.AppendLine("What Each PIT Represents");
                        prompt.AppendLine("--------------------------------");

                        prompt.AppendLine("Each PIT aggregates Areas for Improvement (AFIs) and rotation evaluation feedback into a thematic topic for PEC review.");

                        prompt.AppendLine("Each PIT contains:");
                        prompt.AppendLine("- Title and Definition");
                        prompt.AppendLine("- AFI Frequency");
                        prompt.AppendLine("- Competency / Category");
                        prompt.AppendLine("- Rotation(s)");
                        prompt.AppendLine("- Justification & CPR references");
                        prompt.AppendLine("- Primary ACGME competency");
                        prompt.AppendLine("- Recommended Action Plan");

                        prompt.AppendLine();

                        prompt.AppendLine("What the PEC Should Do");
                        prompt.AppendLine("--------------------------------");
                        prompt.AppendLine("- Review each PIT for program relevance");
                        prompt.AppendLine("- Assign responsible faculty or PEC members");
                        prompt.AppendLine("- Evaluate recommended action plan");
                        prompt.AppendLine("- Document actions in the APE Action Log");

                        prompt.AppendLine();
                        prompt.AppendLine("Scroll below to review each PIT and recommended action plan.");
                        prompt.AppendLine();

                        // ----------------------------------------------------
                        // PIT DETAILS
                        // ----------------------------------------------------

                        foreach (DataRowView pit in dvMyInsightsData)
                        {
                            string model = pit["ActionPlanModel"].ToString().ToLower();

                            prompt.AppendLine("=================================================");
                            prompt.AppendLine($"PIT: {pit["PITTitle"]}");
                            prompt.AppendLine("-------------------------------------------------");

                            prompt.AppendLine($"AFI Frequency: {pit["Frequency"]}");
                            prompt.AppendLine($"Competency / Category: {pit["CompetencyName"]}");
                            prompt.AppendLine($"Rotations: {pit["Rotations"]}");

                            prompt.AppendLine();
                            prompt.AppendLine("PIT Description:");
                            prompt.AppendLine(pit["PITDefinition"].ToString());

                            prompt.AppendLine();
                            prompt.AppendLine("Justification & CPR References:");
                            prompt.AppendLine(pit["Justification"].ToString());
                            prompt.AppendLine(pit["CPRReferences"].ToString().Replace(",", ", "));

                            prompt.AppendLine();
                            prompt.AppendLine($"Recommended Action Plan: {pit["ActionPlanModel"]} Model");

                            prompt.AppendLine(pit["ModelJustification"].ToString());

                            prompt.AppendLine();
                            prompt.AppendLine("Action Plan Steps");
                            prompt.AppendLine("--------------------------------");

                            // ---------------------------------------
                            // 6-SIGMA
                            // ---------------------------------------
                            if (model.Contains("6-sigma"))
                            {
                                prompt.AppendLine($"Define: {pit["Define"]}");
                                prompt.AppendLine($"Measure: {pit["Measure"]}");
                                prompt.AppendLine($"Analyze: {pit["Analyze"]}");
                                prompt.AppendLine($"Improve: {pit["Improve"]}");
                                prompt.AppendLine($"Control: {pit["Control"]}");
                            }
                            // ---------------------------------------
                            // SWOT
                            // ---------------------------------------
                            else if (model.Contains("swot"))
                            {
                                prompt.AppendLine($"Strength: {pit["Strength"]}");
                                prompt.AppendLine($"Weakness: {pit["Weakness"]}");
                                prompt.AppendLine($"Opportunity: {pit["Opportunity"]}");
                                prompt.AppendLine($"Threat: {pit["Threat"]}");
                            }
                            // ---------------------------------------
                            // PDSA
                            // ---------------------------------------
                            else
                            {
                                prompt.AppendLine($"Plan: {pit["Plan"]}");
                                prompt.AppendLine($"Do: {pit["Do"]}");
                                prompt.AppendLine($"Study: {pit["Check"]}");
                                prompt.AppendLine($"Act: {pit["Act"]}");
                            }

                            prompt.AppendLine();
                        }
                    }
                }
            }
            catch
            {
                return "Not Available.";
            }

            return prompt.ToString();
        }

        private static string BuildMyInsightsPrompt(DataSet dsMyInsights, byte isFaculty)
        {
            StringBuilder prompt = new StringBuilder();
           

            if (dsMyInsights == null || dsMyInsights.Tables.Count < 7)
                return "";

            try
            {
                DataTable dtStrengths = dsMyInsights.Tables[1];
                DataTable dtDeficiencies = dsMyInsights.Tables[2];
                DataTable dtPriority = dsMyInsights.Tables[3];
                DataTable dtStrategic = dsMyInsights.Tables[4];
                DataTable dtSummaryCompetencies = dsMyInsights.Tables[6];
                DataTable dtProgression = dsMyInsights.Tables[7];
                DataTable dtGuidance = dsMyInsights.Tables[8];
                DataTable dtCompetencies = dsMyInsights.Tables[5];

                // ----------------------------
                // Department Strengths
                // ----------------------------
                if (dtStrengths.Rows.Count > 0)
                {
                    prompt.AppendLine("Department-Level Strengths");
                    prompt.AppendLine("--------------------------------");

                    foreach (DataRow row in dtStrengths.Rows)
                    {
                        if (dtStrengths.Columns.Contains("Header"))
                            prompt.AppendLine($"• {row["Header"]}: {row["Description"]}");
                        else
                            prompt.AppendLine($"• {row["Description"]}");
                    }

                    prompt.AppendLine();
                }

                // ----------------------------
                // Department Deficiencies
                // ----------------------------
                if (dtDeficiencies.Rows.Count > 0)
                {
                    prompt.AppendLine("Department-Level Deficiencies / Opportunities");
                    prompt.AppendLine("--------------------------------");

                    foreach (DataRow row in dtDeficiencies.Rows)
                    {
                        if (dtDeficiencies.Columns.Contains("Header"))
                            prompt.AppendLine($"• {row["Header"]}: {row["Description"]}");
                        else
                            prompt.AppendLine($"• {row["Description"]}");
                    }

                    prompt.AppendLine();
                }

                // ----------------------------
                // PEC Priority Actions
                // ----------------------------
                if (dtPriority.Rows.Count > 0)
                {
                    prompt.AppendLine("PEC Priority Actions (High-Yield, Low-Lift)");
                    prompt.AppendLine("--------------------------------");

                    foreach (DataRow row in dtPriority.Rows)
                    {
                        if (dtPriority.Columns.Contains("Header"))
                            prompt.AppendLine($"• {row["Header"]}: {row["Description"]}");
                        else
                            prompt.AppendLine($"• {row["Description"]}");
                    }

                    prompt.AppendLine();
                }

                // ----------------------------
                // Strategic Types
                // ----------------------------
                List<long> strategicTypes = dtStrategic.AsEnumerable()
                    .Select(r => r.Field<long>("StrategicTypeId"))
                    .Distinct()
                    .ToList();

                DataView dvStrategic = new DataView(dtStrategic);

                if (strategicTypes.Count > 0)
                {
                    prompt.AppendLine("Summary for the PEC");
                    prompt.AppendLine("--------------------------------");

                    foreach (var type in strategicTypes)
                    {
                        dvStrategic.RowFilter = "StrategicTypeId = " + type;

                        if (dvStrategic.Count > 0)
                        {
                            prompt.AppendLine(dvStrategic[0]["StrategicType"].ToString());

                            foreach (DataRowView row in dvStrategic)
                                prompt.AppendLine($"- {row["StrategicDescription"]}");

                            prompt.AppendLine();
                        }
                    }
                }

                // ----------------------------
                // Competency Details
                // ----------------------------
                DataView dvSummary = new DataView(dtSummaryCompetencies);
                DataView dvProgression = new DataView(dtProgression);
                DataView dvGuidance = new DataView(dtGuidance);

                foreach (DataRow competency in dtCompetencies.Rows)
                {
                    string competencyID = competency["CompetencyID"].ToString();

                    prompt.AppendLine(competency["CompetencyName"].ToString());
                    prompt.AppendLine("--------------------------------");

                    dvSummary.RowFilter = "CompetencyID = " + competencyID;

                    foreach (DataRowView summary in dvSummary)
                    {
                        if (!string.IsNullOrEmpty(summary["CPRName"].ToString()))
                            prompt.AppendLine($"({summary["CPRName"]})");

                        prompt.AppendLine("What Stood Out:");
                        prompt.AppendLine(summary["WhatStoodOut"].ToString());
                        prompt.AppendLine();

                        if (isFaculty == 1)
                        {
                            prompt.AppendLine("Stability and Reliability:");
                            prompt.AppendLine(summary["StabilityandReliability"].ToString());
                            prompt.AppendLine();
                        }

                        if (isFaculty == 0)
                        {
                            dvProgression.RowFilter = "SummaryCompetencyId = " + summary["SummaryCompetencyId"];

                            var levels = dvProgression.ToTable().AsEnumerable()
                                .Select(r => r.Field<string>("TrainingLevel"))
                                .Distinct()
                                .ToList();

                            if (levels.Count > 0)
                            {
                                prompt.AppendLine("Progression by PGY");

                                foreach (var level in levels)
                                {
                                    dvProgression.RowFilter =
                                        $"SummaryCompetencyId = {summary["SummaryCompetencyId"]} AND TrainingLevel='{level}'";

                                    if (dvProgression.Count > 0)
                                    {
                                        prompt.AppendLine($"{dvProgression[0]["TrainingLevel"]}:");
                                        prompt.AppendLine(dvProgression[0]["Description"].ToString());
                                    }
                                }

                                prompt.AppendLine();
                            }
                        }

                        dvGuidance.RowFilter = "SummaryCompetencyId = " + summary["SummaryCompetencyId"];

                        if (dvGuidance.Count > 0)
                        {
                            prompt.AppendLine("Guidance for PEC");

                            foreach (DataRowView guidance in dvGuidance)
                                prompt.AppendLine($"- {guidance["GuidanceText"]}");

                            prompt.AppendLine();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                return "Not Available.";
            }

            return prompt.ToString();
        }

        private static string BuildRotationSummaryComments(DataSet dsMyInsights)
        {
            StringBuilder prompt = new StringBuilder();

            try
            {
                if (dsMyInsights == null || dsMyInsights.Tables.Count == 0)
                    return "Not Available.";

                DataTable dtOverallSummary = dsMyInsights.Tables[0];

                if (dtOverallSummary.Rows.Count == 0)
                    return "Not Available.";

                DataRow overall = dtOverallSummary.Rows[0];                

                prompt.AppendLine("Overall Summary");
                prompt.AppendLine(overall["OverallSummary"].ToString());
                prompt.AppendLine();

                // -------------------------
                // Department Sections
                // -------------------------

                for (int i = 1; i <= 3; i++)
                {
                    DataTable dt = dsMyInsights.Tables[i];

                    string header = "";

                    if (i == 1) header = "Department-Level Strengths";
                    if (i == 2) header = "Department-Level Deficiencies / Opportunities";
                    if (i == 3) header = "PEC Priority Actions (High-Yield, Low-Lift)";

                    if (dt.Rows.Count > 0)
                    {
                        prompt.AppendLine(header);
                        prompt.AppendLine("--------------------------------");

                        foreach (DataRow row in dt.Rows)
                        {
                            if (dt.Columns.Contains("Header"))
                                prompt.AppendLine($"• {row["Header"]}: {row["Description"]}");
                            else
                                prompt.AppendLine($"• {row["Description"]}");
                        }

                        prompt.AppendLine();
                    }
                }

                // -------------------------
                // Summary for PEC
                // -------------------------

                DataTable dtSummaryPOC = dsMyInsights.Tables[4];
                DataTable dtSummaryPOCDetails = dsMyInsights.Tables[5];

                var pecSections = dtSummaryPOC.AsEnumerable()
                    .Where(r => r.Field<int>("IsCategory") == 0)
                    .Select(r => new
                    {
                        ID = r.Field<long>("ID"),
                        Name = r.Field<string>("DisplayName")
                    })
                    .Distinct()
                    .ToList();

                DataView dvDetails = new DataView(dtSummaryPOCDetails);

                if (pecSections.Count > 0)
                {
                    prompt.AppendLine("Summary for the PEC");
                    prompt.AppendLine("--------------------------------");

                    foreach (var section in pecSections)
                    {
                        dvDetails.RowFilter = "SummaryForPECID = " + section.ID;

                        if (dvDetails.Count > 0)
                        {
                            prompt.AppendLine(section.Name + ":");

                            foreach (DataRowView row in dvDetails)
                            {
                                prompt.AppendLine($"  - {row["Description"]}");
                            }

                            prompt.AppendLine();
                        }
                    }
                }

                // -------------------------
                // Competency Details
                // -------------------------

                DataTable dtCompetencyDetails = dsMyInsights.Tables[6];
                DataTable dtGuidance = dsMyInsights.Tables[7];

                var competencies = dtSummaryPOC.AsEnumerable()
                    .Where(r => r.Field<int>("IsCategory") == 1)
                    .Select(r => new
                    {
                        ID = r.Field<long>("ID"),
                        Name = r.Field<string>("DisplayName")
                    })
                    .Distinct()
                    .ToList();

                DataView dvCompDetails = new DataView(dtCompetencyDetails);
                DataView dvGuidance = new DataView(dtGuidance);

                foreach (var competency in competencies)
                {
                    prompt.AppendLine(competency.Name);
                    prompt.AppendLine("--------------------------------");

                    dvCompDetails.RowFilter = "SummaryForPECID = " + competency.ID;

                    foreach (DataRowView row in dvCompDetails)
                    {
                        prompt.AppendLine("What Stood Out:");
                        prompt.AppendLine(row["WhatStoodOut"].ToString());
                        prompt.AppendLine();

                        prompt.AppendLine("Stability Reliability:");
                        prompt.AppendLine(row["StabilityReliability"].ToString());
                        prompt.AppendLine();

                        dvGuidance.RowFilter = "DomainDetailID = " + row["ID"];

                        if (dvGuidance.Count > 0)
                        {
                            prompt.AppendLine("Guidance for PEC:");

                            foreach (DataRowView g in dvGuidance)
                            {
                                prompt.AppendLine($"- {g["GuidanceText"]}");
                            }

                            prompt.AppendLine();
                        }
                    }
                }
            }
            catch(Exception ex)
            {
                prompt.AppendLine("Not Available.");
                //Supress Error. 
            }

            return prompt.ToString();
        }

        public static async Task<DataSet> SaveMyInsightsNarrativeQuality(APIDataBaseContext _context, MyInsightsNarrativeQualityRequest input, MyInsightsNarrativeQualityResponse insightResponse)
        {
            return await Task.Run(() =>
            {
                DataSet dsResultSet = new DataSet();
                SqlParameter[] parameters = new SqlParameter[]
                        {
                        new SqlParameter("@EvaluatorID", input.EvaluatorID),
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@CreatedBy", input.UserID),
                        new SqlParameter("@Prompt", insightResponse.Prompt),
                        new SqlParameter("@Json", insightResponse.ResultJSON),
                        new SqlParameter("@HistoryID", input.HistoryID)

                        };
                dsResultSet = _context.ExecuteStoredProcedure("SaveMyInsightsNarrativeQualityReport", parameters);
                return dsResultSet;
            });
        }

        public static async Task<string> GetEvaluationCommentsForMyInsightsNarrativeQuality(APIDataBaseContext _context, MyInsightsNarrativeQualityRequest input)
        {
            DataSet dsResult = new DataSet();
            string prompt = string.Empty;
            string comments = string.Empty;
            SqlParameter[] parameters = new SqlParameter[]
                    {
                        new SqlParameter("@DepartmentID", input.DepartmentID),
                        new SqlParameter("@EvaluatorID", input.EvaluatorID),
                        new SqlParameter("@StartDate", input.StartDate),
                        new SqlParameter("@EndDate", input.EndDate)                       

                    };
            dsResult = _context.ExecuteStoredProcedure("GetEvaluationCommentsForMyInsightsNarrativeQuality", parameters);
            if(dsResult != null && dsResult.Tables.Count > 0)
            {
                var promptInfo = dsResult.Tables[0]
                    .AsEnumerable()
                    .Select(x => new PromptInfoModel
                    {
                        Prompt = x.Field<string>("Prompt"),
                        EvaluatorFullName = x.Field<string>("EvaluatorFullName"),
                        StartDate = x.Field<string>("StartDate"),
                        EndDate = x.Field<string>("EndDate"),
                        Role = x.Field<string>("Role"),
                        DateRange = x.Field<string>("DateRange"),
                        ReviewedEvaluations = x.Field<Int32>("ReviewedEvaluations")
                    })
                    .FirstOrDefault();

                prompt = promptInfo.Prompt;               
                var templates = dsResult.Tables[1]
                .AsEnumerable()
                .Select(x => new TemplateModel
                {
                    TemplateID = x.Field<long>("TemplateID"),
                    TemplateName = x.Field<string>("TemplateName"),
                    ProgramName = x.Field<string>("ProgramName")
                })
                .ToList();

                var templateUsers = dsResult.Tables[2]
                .AsEnumerable()
                .Select(x => new TemplateUserModel
                {
                    TemplateID = x.Field<long>("TemplateID"),
                    SubjectUserID = x.Field<long>("SubjectUserID"),
                    UserFullName = x.Field<string>("UserFullName")
                })
                .ToList();

                var questionComments = dsResult.Tables[3]
                .AsEnumerable()
                .Select(x => new QuestionCommentModel
                {
                    EvaluationID = x.Field<long>("EvaluationID"),
                    TemplateID = x.Field<long>("TemplateID"),
                    SubjectUserID = x.Field<long>("SubjectUserID"),
                    QuestionID = x.Field<long>("QuestionID"),

                    RotationName = x.Field<string>("RotationName"),
                    Question = x.Field<string>("Question"),

                    Comments = x.Field<string>("Comments"),
                    EWComments = x.Field<string>("EWComments"),
                    EEComments = x.Field<string>("EEComments"),
                    EPAEWComments = x.Field<string>("EPAEWComments"),
                    EPAEEComments = x.Field<string>("EPAEEComments"),
                    EPAComments = x.Field<string>("EPAComments"),
                    EvaluationPeriod = x.Field<string>("EvaluationPeriod")
                })
                .ToList();


                var evaluatorComments = dsResult.Tables[4]
                .AsEnumerable()
                .Select(x => new EvaluatorCommentModel
                {
                    EvaluationID = x.Field<long>("EvaluationID"),
                    TemplateID = x.Field<long>("TemplateID"),
                    SubjectUserID = x.Field<long>("SubjectUserID"),

                    EvaluatorComments = x.Field<string>("EvaluatorComments"),
                    ReviewComments = x.Field<string>("ReviewComments"),

                    RotationName = x.Field<string>("RotationName"),
                    EvaluationPeriod = x.Field<string>("EvaluationPeriod")

                })
                .ToList();

                var sageComments = dsResult.Tables[5]
                .AsEnumerable()
                .Select(x => new SageCommentModel
                {
                    EvaluationID = x.Field<long>("EvaluationID"),
                    TemplateID = x.Field<long>("TemplateID"),
                    SubjectUserID = x.Field<long>("SubjectUserID"),

                    QuestionDescription = x.Field<string>("QuestionDescription"),

                    HeaderType = x.Field<string>("HeaderType"),

                    SectionName = x.Field<string>("SectionName"),

                    SectionNumber = x.Field<int>("SectionNumber"),

                    Answer = x.Field<string>("Answer"),

                    QuestionID = x.Field<long>("QuestionID"),

                    MainQuestionID = x.IsNull("MainQuestionID")
                        ? null
                        : x.Field<long?>("MainQuestionID")
                })
                .ToList();
                comments = await FormatNarrativeComments(promptInfo, templates,templateUsers,questionComments,evaluatorComments,sageComments);
                prompt = prompt.Replace("[evaluator narrative evaluation dataset]", comments);
            }

            return prompt;
        }

        private static async Task<string> FormatNarrativeComments(
        PromptInfoModel promptInfo,
        List<TemplateModel> templates,
        List<TemplateUserModel> templateUsers,
        List<QuestionCommentModel> questionComments,
        List<EvaluatorCommentModel> evaluatorComments,
        List<SageCommentModel> sageComments)
        {
            return await Task.Run(() =>
            {
                var sb = new StringBuilder();

                if (promptInfo != null)
                {
                    sb.AppendLine("Evaluator Information");
                    sb.AppendLine($"Evaluator Name: {promptInfo.EvaluatorFullName}");
                    sb.AppendLine($"Evaluator Role: {promptInfo.Role}");
                    sb.AppendLine($"Date Range: {promptInfo.StartDate} - {promptInfo.EndDate}");
                    sb.AppendLine($"Evaluations Reviewed: {promptInfo.ReviewedEvaluations}");
                    sb.AppendLine();
                }

                foreach (var template in templates.OrderBy(x => x.TemplateName))
                {
                    sb.AppendLine($"Template: {template.TemplateName}");

                    if (!string.IsNullOrWhiteSpace(template.ProgramName))
                    {
                        sb.AppendLine($"Program: {template.ProgramName}");
                    }

                    sb.AppendLine();

                    var users = templateUsers
                        .Where(x => x.TemplateID == template.TemplateID)
                        .OrderBy(x => x.UserFullName)
                        .ToList();

                    foreach (var user in users)
                    {
                        var userQuestionComments = questionComments
                            .Where(x =>
                                x.TemplateID == user.TemplateID &&
                                x.SubjectUserID == user.SubjectUserID)
                            .OrderBy(x => x.EvaluationID)
                            .ThenBy(x => x.QuestionID)
                            .ToList();


                        var evalComments = evaluatorComments
                           .Where(x =>
                               x.TemplateID == user.TemplateID &&
                               x.SubjectUserID == user.SubjectUserID)
                           .OrderBy(x => x.EvaluationID)
                           .ToList();

                        var sageRows = sageComments
                           .Where(x =>
                               x.TemplateID == user.TemplateID &&
                               x.SubjectUserID == user.SubjectUserID)
                           .OrderBy(x => x.EvaluationID)
                           .ThenBy(x => x.SectionNumber)
                           .ToList();

                        if (userQuestionComments.Count > 0 || evalComments.Count > 0 || sageRows.Count > 0)
                        {
                            sb.AppendLine($"\tEvaluatee: {HtmlDecode(user.UserFullName)}");
                            sb.AppendLine();
                        }

                        #region Table 4 - Question Comments                        

                        foreach (var question in userQuestionComments)
                        {
                            sb.AppendLine(
                                $"\t\tEvaluation Comments- ({question.EvaluationPeriod}: Rotation: {HtmlDecode(question.RotationName)}):");

                            sb.AppendLine();

                            sb.AppendLine(
                                $"\t\tQuestion: {HtmlDecode(question.Question)}");

                            var allComments = new List<string>
                            {
                                question.Comments,
                                question.EWComments,
                                question.EEComments,
                                question.EPAEWComments,
                                question.EPAEEComments,
                                question.EPAComments
                            }
                            .Where(x => !string.IsNullOrWhiteSpace(x))
                            .Select(x => HtmlDecode(x.Trim()))
                            .Distinct()
                            .ToList();

                            if (allComments.Any())
                            {
                                sb.AppendLine("\t\tAnswer:");

                                foreach (var comment in allComments)
                                {
                                    sb.AppendLine($"\t\t{comment}");
                                    sb.AppendLine();
                                }
                            }

                            sb.AppendLine();
                        }

                        #endregion

                        #region Table 5 - Evaluator Comments                       

                        if (evalComments.Any())
                        {
                            sb.AppendLine("\t\tOverall Evaluator Comments");
                            sb.AppendLine();

                            foreach (var ec in evalComments)
                            {
                                if (!string.IsNullOrWhiteSpace(ec.EvaluatorComments))
                                {
                                    sb.AppendLine(
                                        $"\t\tEvaluation Comments- ({ec.EvaluationPeriod}: Rotation: {HtmlDecode(ec.RotationName)}):");

                                    sb.AppendLine(
                                        $"\t\t{HtmlDecode(ec.EvaluatorComments)}");

                                    sb.AppendLine();
                                }

                                if (!string.IsNullOrWhiteSpace(ec.ReviewComments))
                                {
                                    sb.AppendLine(
                                        $"\t\tReview Comments ({HtmlDecode(ec.RotationName)}):");

                                    sb.AppendLine(
                                        $"\t\t{HtmlDecode(ec.ReviewComments)}");

                                    sb.AppendLine();
                                }
                            }
                        }

                        #endregion

                        #region Table 6 - Sage Comments                       

                        if (sageRows.Any())
                        {
                            sb.AppendLine("\t\tSAGE Narrative Comments");
                            sb.AppendLine();

                            var mainQuestions = sageRows
                                .Where(x => x.MainQuestionID == null)
                                .OrderBy(x => x.SectionNumber)
                                .ToList();

                            foreach (var main in mainQuestions)
                            {
                                sb.AppendLine(
                                    $"\t\tMain Question ({HtmlDecode(main.SectionName)})");

                                sb.AppendLine();

                                var guideQuestions = sageRows
                                    .Where(x =>
                                        x.MainQuestionID == main.QuestionID &&
                                        x.EvaluationID == main.EvaluationID)
                                    .OrderBy(x => x.QuestionID)
                                    .ToList();

                                if (guideQuestions.Any())
                                {
                                    sb.AppendLine("\t\tGuiding Prompts");

                                    foreach (var guide in guideQuestions)
                                    {
                                        sb.AppendLine();

                                        sb.AppendLine(
                                            $"\t\t- {HtmlDecode(guide.QuestionDescription)}");

                                        if (!string.IsNullOrWhiteSpace(guide.Answer))
                                        {
                                            sb.AppendLine();
                                            sb.AppendLine("\t\tAnswer:");
                                            sb.AppendLine(
                                                $"\t\t{HtmlDecode(guide.Answer)}");
                                        }
                                    }

                                    sb.AppendLine();
                                }

                                if (!string.IsNullOrWhiteSpace(main.Answer))
                                {
                                    sb.AppendLine("\t\tAnswer:");
                                    sb.AppendLine(
                                        $"\t\t{HtmlDecode(main.Answer)}");

                                    sb.AppendLine();
                                }
                            }
                        }

                        #endregion

                        sb.AppendLine();
                        //sb.AppendLine(new string('-', 120));
                        sb.AppendLine();
                    }
                }

                return Regex.Replace(
                    sb.ToString(),
                    @"(\r?\n){3,}",
                    Environment.NewLine + Environment.NewLine);
            });
        }

        private static string HtmlDecode(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return System.Web.HttpUtility.HtmlDecode(value).Trim();
        }

        public static bool IsValidJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return false;

            try
            {
                JToken.Parse(json);
                return true;
            }
            catch
            {
                return false;
            }
        }

    }
}
