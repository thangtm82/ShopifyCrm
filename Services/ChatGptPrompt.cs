using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RestSharp;
using Serilog;

namespace ShopifyCrm.Services
{
    public class ChatGptPrompt
    {
        private readonly string cookies;
        private string accessToken = "";
        private readonly string baseUrl = "http://103.110.32.67:8080/backend-api/";
        public ChatGptPrompt(string cookies)
        {
            this.cookies = cookies;
        }
        public async Task<byte[]> ChatGPTEditGenImageAsync(string imagePath, string prompt, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
            ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
            cancellationToken.ThrowIfCancellationRequested();
            var step = "generation-reference";
            var field = "source";
            try
            {
                var file = new FileInfo(imagePath);
                if (!file.Exists) throw new MockupDiagnosticException("generation-reference", "source", "file_missing");
                var fileSize = file.Length;
                if (fileSize == 0 || fileSize > SourceConverter.MaxInputBytes)
                    throw new MockupDiagnosticException("generation-reference", "source", fileSize == 0 ? "empty_bytes" : "byte_limit");
                var fileName = file.Name;
                step = "generation-auth"; field = "authentication";
                await GetAccessTokenAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                step = "generation-upload-reservation"; field = "upload";
                var (fileId, uploadUrl) = await UploadFilesAsync(fileName, fileSize, cancellationToken);
                if (string.IsNullOrWhiteSpace(fileId) || string.IsNullOrWhiteSpace(uploadUrl))
                    throw new MockupDiagnosticException("generation-upload-reservation", "upload", "upload_reservation_failed");
                cancellationToken.ThrowIfCancellationRequested();
                step = "generation-upload"; field = "upload";
                if (!await PutFileRawAsync(uploadUrl, imagePath, cancellationToken))
                    throw new MockupDiagnosticException("generation-upload", "upload", "upload_failed");
                cancellationToken.ThrowIfCancellationRequested();
                step = "generation-upload-processing"; field = "upload";
                await ProcessUploadedFileAsync(fileId, fileName, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                step = "generation-request"; field = "conversation";
                var conversationId = await ConversationWithFileAsync(prompt, fileId, fileName, fileSize, cancellationToken);
                if (string.IsNullOrWhiteSpace(conversationId))
                    throw new MockupDiagnosticException("generation-request", "conversation", "generation_request_failed");
                for (var check = 0; check < 120; check++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    step = "generation-poll"; field = "conversation";
                    var generatedFileId = await GetConversionDetailAsync(conversationId, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(generatedFileId))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        step = "generation-download"; field = "artifact";
                        var downloadUrl = await GetDownloadLinkAsync(generatedFileId, cancellationToken);
                        if (string.IsNullOrWhiteSpace(downloadUrl))
                            throw new MockupDiagnosticException("generation-download", "artifact", "download_link_missing");
                        cancellationToken.ThrowIfCancellationRequested();
                        step = "generation-download"; field = "artifact";
                        var bytes = await DownloadFileAsync(downloadUrl, cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        MockupPolicy.RequireArtifact(bytes, "generation-output");
                        return bytes;
                    }
                    if (check < 119) await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
                throw new MockupDiagnosticException("generation-poll", "conversation", "poll_timeout");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (MockupDiagnosticException) { throw; }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or TimeoutException)
            {
                throw new MockupDiagnosticException(step, field, e is HttpRequestException ? "transport_error" :
                    e is OperationCanceledException or TimeoutException ? "provider_timeout" : "artifact_io", e);
            }
        }

        public void GetAccessToken() => GetAccessTokenAsync().GetAwaiter().GetResult();

        public virtual async Task GetAccessTokenAsync(CancellationToken cancellationToken = default)
        {
            accessToken = "";
            cancellationToken.ThrowIfCancellationRequested();
            {
                var options = new RestClientOptions()
                {
                    UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/137.0.0.0 Safari/537.36",
                };
                using var client = new RestClient(options);
                var request = new RestRequest("https://chatgpt.com/api/auth/session", Method.Get);
                request.AddHeader("accept", "*/*");
                request.AddHeader("accept-language", "vi-VN,vi;q=0.9,fr-FR;q=0.8,fr;q=0.7,en-US;q=0.6,en;q=0.5");
                request.AddHeader("priority", "u=1, i");
                request.AddHeader("sec-ch-ua", "\"Google Chrome\";v=\"137\", \"Chromium\";v=\"137\", \"Not/A)Brand\";v=\"24\"");
                request.AddHeader("sec-ch-ua-mobile", "?0");
                request.AddHeader("sec-ch-ua-platform", "\"Windows\"");
                request.AddHeader("sec-fetch-dest", "empty");
                request.AddHeader("sec-fetch-mode", "cors");
                request.AddHeader("sec-fetch-site", "same-origin");
                request.AddHeader("Cookie", cookies);
                var response = await client.ExecuteAsync(request, cancellationToken);
                var token = ReadString(ReadObject(response), "accessToken");
                if (string.IsNullOrWhiteSpace(token))
                    throw new MockupDiagnosticException("generation-auth", "authentication", "authentication_failed");
                accessToken = token;
            }
        }
        public (string, string) UploadFiles(string fileName, long fileSize) => UploadFilesAsync(fileName, fileSize).GetAwaiter().GetResult();

        public virtual async Task<(string, string)> UploadFilesAsync(string fileName, long fileSize, CancellationToken cancellationToken = default)
        {
            try
            {
                var options = new RestClientOptions()
                {
                    UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/147.0.0.0 Safari/537.36",
                };
                using var client = new RestClient(options);
                var request = new RestRequest($"{baseUrl}files", Method.Post);
                AddFileHeaders(request);
                request.AddHeader("sec-ch-ua-platform-version", "\"10.0.0\"");
                var body = JsonConvert.SerializeObject(new
                {
                    file_name = fileName, file_size = fileSize, use_case = "multimodal",
                    timezone_offset_min = -420, reset_rate_limits = false,
                    library_persistence_mode = "opportunistic"
                });
                request.AddStringBody(body, DataFormat.Json);
                RestResponse response = await client.ExecuteAsync(request, cancellationToken);
                var oObj = ReadObject(response);
                if (!string.Equals(ReadString(oObj, "status"), "success", StringComparison.OrdinalIgnoreCase))
                {
                    return (string.Empty, string.Empty);
                }
                var fileId = ReadString(oObj, "file_id");
                var uploadUrl = ReadString(oObj, "upload_url");
                if (string.IsNullOrEmpty(fileId) || string.IsNullOrEmpty(uploadUrl))
                    return (string.Empty, string.Empty);
                return (fileId, uploadUrl);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log.Error(ex, "ChatGPT file upload reservation failed.");
                return (string.Empty, string.Empty);
            }
        }
        public bool PutFileRaw(string uploadUrl, string filePath) => PutFileRawAsync(uploadUrl, filePath).GetAwaiter().GetResult();

        public virtual async Task<bool> PutFileRawAsync(string uploadUrl, string filePath, CancellationToken cancellationToken = default)
        {
            try
            {
                //Read bytes
                var fileBytes = await File.ReadAllBytesAsync(filePath, cancellationToken);
                var options = new RestClientOptions()
                {
                };
                using var client = new RestClient(options);
                var request = new RestRequest(uploadUrl, Method.Put);
                request.AddHeader("content-type", "image/png");
                request.AddHeader("x-ms-blob-type", "BlockBlob");
                request.AddParameter("image/png", fileBytes, ParameterType.RequestBody);
                RestResponse response = await client.ExecuteAsync(request, cancellationToken);
                var statusCode = response.StatusCode;
                if (statusCode == System.Net.HttpStatusCode.Created || statusCode == System.Net.HttpStatusCode.OK)
                {
                    return true;
                }
                return false;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log.Error(ex, "ChatGPT raw file upload failed.");
                return false;
            }
        }
        public void ProcessUploadedFile(string fileId, string fileName) => ProcessUploadedFileAsync(fileId, fileName).GetAwaiter().GetResult();

        public virtual async Task ProcessUploadedFileAsync(string fileId, string fileName, CancellationToken cancellationToken = default)
        {
            var options = new RestClientOptions()
            {
                UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/147.0.0.0 Safari/537.36",
            };
            using var client = new RestClient(options);
            var request = new RestRequest($"{baseUrl}/files/process_upload_stream", Method.Post);
            AddFileHeaders(request);
            var body = JsonConvert.SerializeObject(new
            {
                file_id = fileId, use_case = "multimodal", index_for_retrieval = false,
                file_name = fileName, entry_surface = "chat_composer"
            });
            request.AddStringBody(body, DataFormat.Json);
            var response = await client.ExecuteAsync(request, cancellationToken);
            if (!response.IsSuccessful)
                throw new MockupDiagnosticException("generation-upload-processing", "upload", "upload_processing_failed");
        }
        public string ConversationWithFile(string chatMsg, string fileId, string fileName, long fileSize) => ConversationWithFileAsync(chatMsg, fileId, fileName, fileSize).GetAwaiter().GetResult();

        public virtual async Task<string> ConversationWithFileAsync(string chatMsg, string fileId, string fileName, long fileSize, CancellationToken cancellationToken = default)
        {
            try
            {
                const string modelName = "gpt-image-1.5";
                var options = new RestClientOptions()
                {
                    UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/137.0.0.0 Safari/537.36",
                };
                using var client = new RestClient(options);
                var request = new RestRequest($"{baseUrl}conversation", Method.Post);
                AddConversationHeaders(request);
                request.AddHeader("Content-Type", "application/json");
                var messageId = Guid.NewGuid().ToString();
                long timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var body = JsonConvert.SerializeObject(new
                {
                    turn_attribution = new
                    {
                        turn_trigger = "composer"
                    },
                    action = "next",
                    model = modelName,
                    parent_message_id = "client-created-root",
                    timezone = "Asia/Saigon",
                    timezone_offset_min = -420,
                    is_do_not_remember = false,
                    client_contextual_info = new
                    {
                        app_name = "chatgpt.com",
                        app_surface = "codex_browser",
                        has_web_push_capabilities = true,
                        web_push_notification_permission = "granted"
                    },
                    local_function_names = new object[]
                    {
                        "local.continue_in_work"
                    },
                    messages = new object[]
                    {
                        new
                        {
                            author = new
                            {
                                metadata = new JObject(),
                                name = (object?)null,
                                role = "user"
                            },
                            channel = (object?)null,
                            content = new
                            {
                                content_type = "multimodal_text",
                                parts = new object[]
                                {
                                    new
                                    {
                                        asset_pointer = $"sediment://{fileId}",
                                        content_type = "image_asset_pointer",
                                        height = 1024,
                                        size_bytes = fileSize,
                                        width = 1024
                                    },
                                    chatMsg
                                }
                            },
                            create_time = timestamp,
                            end_turn = (object?)null,
                            id = messageId,
                            metadata = new
                            {
                                automation_creation_attribution = new
                                {
                                    origin = "conversation"
                                },
                                file_upload_slot_prefetch_attribution = new
                                {
                                    actual_path = "reservation",
                                    reason = "ready"
                                },
                                attachments = new object[]
                                {
                                    new
                                    {
                                        height = 1200,
                                        id = fileId,
                                        mime_type = "image/png",
                                        name = fileName,
                                        size = fileSize,
                                        source = "local",
                                        width = 1200
                                    }
                                }
                            },
                            recipient = "all",
                            status = "finished_successfully",
                            update_time = (object?)null,
                            weight = 1
                        }
                    },
                    supported_encodings = new object[]
                    {
                        "v1"
                    },
                    genui_state_snapshots = Array.Empty<object>(),
                    client_prepare_state = "success"
                });
                request.AddStringBody(body, DataFormat.Json);
                var response = await client.ExecuteAsync(request, cancellationToken);
                return response.IsSuccessful ? ReadConversationId(response.Content) : string.Empty;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log.Error(ex, "ChatGPT operation failed.");
                return string.Empty;
            }
        }
        public string GetConversionDetail(string conversationId) => GetConversionDetailAsync(conversationId).GetAwaiter().GetResult();

        public virtual async Task<string> GetConversionDetailAsync(string conversationId, CancellationToken cancellationToken = default)
        {
            try
            {
                var options = new RestClientOptions()
                {
                    UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/137.0.0.0 Safari/537.36",
                };
                using var client = new RestClient(options);
                var request = new RestRequest($"{baseUrl}conversation/{conversationId}", Method.Get);
                AddConversationHeaders(request);
                RestResponse response = await client.ExecuteAsync(request, cancellationToken);
                if (!response.IsSuccessful || ReadObject(response) is not { } payload)
                    throw new MockupDiagnosticException("generation-poll", "conversation", "poll_failed");
                return ReadAssetPointer(payload);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Error(ex, "ChatGPT conversation polling failed.");
                throw new MockupDiagnosticException("generation-poll", "conversation", "poll_failed");
            }
        }
        public string GetDownloadLink(string fileId) => GetDownloadLinkAsync(fileId).GetAwaiter().GetResult();

        public virtual async Task<string> GetDownloadLinkAsync(string fileId, CancellationToken cancellationToken = default)
        {
            try
            {
                var options = new RestClientOptions()
                {
                    UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/147.0.0.0 Safari/537.36",
                };
                using var client = new RestClient(options);
                var request = new RestRequest($"{baseUrl}files/download/{fileId}?inline=true", Method.Get);
                AddConversationHeaders(request);
                RestResponse response = await client.ExecuteAsync(request, cancellationToken);
                var oObj = ReadObject(response);
                if (!string.Equals(ReadString(oObj, "status"), "success", StringComparison.OrdinalIgnoreCase))
                {
                    return string.Empty;
                }
                var downloadUrl = ReadString(oObj, "download_url");
                return downloadUrl;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Log.Error(ex, "ChatGPT operation failed.");
                return string.Empty;
            }
        }
        public byte[] DownloadFile(string downloadUrl) => DownloadFileAsync(downloadUrl).GetAwaiter().GetResult();

        public virtual async Task<byte[]> DownloadFileAsync(string downloadUrl, CancellationToken cancellationToken = default)
        {
            if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0)
                throw new MockupDiagnosticException("generation-download", "artifact", "unsafe_url");
            var backend = new Uri(baseUrl);
            // Preserve backend's local download alias, but match authority, not arbitrary string prefixes.
            if (uri.Scheme == "http" && uri.Host == "localhost" && uri.Port == 5005)
                uri = new UriBuilder(uri) { Host = backend.Host, Port = backend.Port }.Uri;
            try
            {
            if (uri.Scheme != backend.Scheme || uri.Authority != backend.Authority)
                return await SourcePreprocessor.DownloadPublicAsync(uri.AbsoluteUri, cancellationToken);

            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };
            using var http = new HttpClient(handler);
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            return await SourcePreprocessor.DownloadAsync(http, uri.AbsoluteUri, TimeSpan.FromSeconds(30), cancellationToken);
            }
            catch (MockupDiagnosticException e)
            { throw new MockupDiagnosticException("generation-download", "artifact", e.Rule, e); }
        }

        private void AddConversationHeaders(RestRequest request)
        {
            request.AddHeader("Accept-Language", "vi-VN,vi;q=0.9,fr-FR;q=0.8,fr;q=0.7,en-US;q=0.6,en;q=0.5");
            request.AddHeader("Authorization", $"Bearer {accessToken}");
            request.AddHeader("Connection", "keep-alive");
            request.AddHeader("OAI-Device-Id", "e89ffedd-862c-43b8-88f5-665abf4c9231");
            request.AddHeader("OAI-Language", "vi-VN");
            request.AddHeader("OpenAI-Sentinel-Chat-Requirements-Token", "440a4724-9685-4e6b-ba20-f996a98ea248");
            request.AddHeader("Sec-Fetch-Dest", "empty");
            request.AddHeader("Sec-Fetch-Mode", "cors");
            request.AddHeader("Sec-Fetch-Site", "same-origin");
            request.AddHeader("accept", "text/event-stream");
            request.AddHeader("sec-ch-ua", "\"Google Chrome\";v=\"137\", \"Chromium\";v=\"137\", \"Not/A)Brand\";v=\"24\"");
            request.AddHeader("sec-ch-ua-mobile", "?0");
            request.AddHeader("sec-ch-ua-platform", "\"Windows\"");
        }

        private void AddFileHeaders(RestRequest request)
        {
            request.AddHeader("OAI-Language", "vi-VN");
            request.AddHeader("sec-ch-ua-platform", "\"Windows\"");
            request.AddHeader("Authorization", $"Bearer {accessToken}");
            request.AddHeader("sec-ch-ua-full-version-list", "\"Google Chrome\";v=\"147.0.7727.102\", \"Not.A/Brand\";v=\"8.0.0.0\", \"Chromium\";v=\"147.0.7727.102\"");
            request.AddHeader("sec-ch-ua", "\"Google Chrome\";v=\"147\", \"Not.A/Brand\";v=\"8\", \"Chromium\";v=\"147\"");
            request.AddHeader("sec-ch-ua-bitness", "\"64\"");
            request.AddHeader("sec-ch-ua-model", "\"\"");
            request.AddHeader("sec-ch-ua-mobile", "?0");
            request.AddHeader("OAI-Client-Build-Number", "6232230");
            request.AddHeader("sec-ch-ua-arch", "\"x86\"");
            request.AddHeader("sec-ch-ua-full-version", "\"147.0.7727.102\"");
            request.AddHeader("Content-Type", "application/json");
        }

        private static JObject? ReadObject(RestResponse response)
        {
            if (!response.IsSuccessful || string.IsNullOrWhiteSpace(response.Content))
                return null;
            try
            {
                return JObject.Parse(response.Content);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string ReadString(JToken? value, string name)
        {
            return value is JObject obj && obj[name]?.Type == JTokenType.String
                ? obj[name]!.Value<string>() ?? string.Empty
                : string.Empty;
        }

        private static string ReadConversationId(string? content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return string.Empty;
            // Responses may be JSON or server-sent events. Ignore non-JSON events and [DONE].
            try
            {
                return ReadString(JObject.Parse(content), "conversation_id");
            }
            catch (JsonException)
            {
                using var reader = new StringReader(content);
                while (reader.ReadLine() is { } line)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal))
                        continue;
                    try
                    {
                        var id = ReadString(JObject.Parse(line.Substring(5).Trim()), "conversation_id");
                        if (!string.IsNullOrEmpty(id))
                            return id;
                    }
                    catch (JsonException)
                    {
                        // A stream can include keep-alives and completion markers.
                    }
                }
                return string.Empty;
            }
        }

        private static string ReadAssetPointer(JObject? conversation)
        {
            // Explicit provider error envelopes and terminal message states are failures, never pending.
            static bool HasError(JObject? value) => value?["error"] is { Type: not JTokenType.Null } error &&
                !(error.Type == JTokenType.Boolean && error.Value<bool>() == false);
            static bool Failed(JObject? value) => ReadString(value, "status") is "failed" or "error" or "cancelled" or "canceled";
            var mapping = conversation?["mapping"] as JObject;
            if (HasError(conversation) || Failed(conversation))
                throw new MockupDiagnosticException("generation-poll", "conversation", "poll_failed");
            var currentId = ReadString(conversation, "current_node");
            var node = mapping?[currentId] as JObject;
            static void CheckMessage(JObject? node)
            {
                if (node?["message"] is JObject message && (HasError(message) || Failed(message)))
                    throw new MockupDiagnosticException("generation-poll", "conversation", "poll_failed");
            }
            CheckMessage(node);
            // Preserve the original search: parent, then grandparent (never current node).
            for (var depth = 0; depth < 2; depth++)
            {
                var parentId = ReadString(node, "parent");
                node = mapping?[parentId] as JObject;
                CheckMessage(node);
                var content = (node?["message"] as JObject)?["content"] as JObject;
                if (!string.Equals(ReadString(content, "content_type"), "multimodal_text", StringComparison.OrdinalIgnoreCase))
                    continue;
                var parts = content?["parts"] as JArray;
                var pointer = parts is { Count: > 0 } ? ReadString(parts[0], "asset_pointer") : string.Empty;
                return pointer.Replace("sediment://", "");
            }
            return string.Empty;
        }
    }
}
