using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ShopifyCrm.Models
{
    public class QuoteApiResponse
    {
        [JsonProperty("data")]
        public List<Quote> Data { get; set; }

        [JsonProperty("pagination")]
        public Pagination Pagination { get; set; }

        [JsonProperty("links")]
        public ApiLinks Links { get; set; }

        [JsonProperty("meta")]
        public ApiMeta Meta { get; set; }
    }

    public class Quote
    {
        [JsonProperty("object")]
        public string Object { get; set; }

        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("type")]
        public string Type { get; set; }

        [JsonProperty("submission_number")]
        public int SubmissionNumber { get; set; }

        [JsonProperty("customiser_id")]
        public int CustomiserId { get; set; }

        [JsonProperty("form_id")]
        public int FormId { get; set; }

        [JsonProperty("responses")]
        public List<QuoteFieldResponse> Responses { get; set; }

        [JsonProperty("files")]
        public List<QuoteFile> Files { get; set; }

        [JsonProperty("design")]
        public JToken Design { get; set; }

        [JsonProperty("ad_click_ids")]
        public JObject AdClickIds { get; set; }

        [JsonProperty("utm_params")]
        public JObject UtmParams { get; set; }

        [JsonProperty("created_at")]
        public DateTime CreatedAt { get; set; }
    }

    public class QuoteFieldResponse
    {
        [JsonProperty("field_id")]
        public string FieldId { get; set; }

        [JsonProperty("label")]
        public string Label { get; set; }

        [JsonProperty("input_type")]
        public string InputType { get; set; }

        [JsonProperty("value")]
        public JToken Value { get; set; }
    }

    public class QuoteFile
    {
        [JsonProperty("field_id")]
        public string FieldId { get; set; }

        [JsonProperty("file_index")]
        public int FileIndex { get; set; }

        [JsonProperty("kind")]
        public string Kind { get; set; }

        [JsonProperty("original_filename")]
        public string OriginalFilename { get; set; }

        [JsonProperty("url")]
        public string Url { get; set; }
    }

    public class Pagination
    {
        [JsonProperty("has_more")]
        public bool HasMore { get; set; }

        [JsonProperty("next_cursor")]
        public string NextCursor { get; set; }
    }

    public class ApiLinks
    {
        [JsonProperty("self")]
        public string Self { get; set; }

        [JsonProperty("documentation")]
        public string Documentation { get; set; }

        [JsonProperty("next")]
        public string Next { get; set; }
    }

    public class ApiMeta
    {
        [JsonProperty("api_version")]
        public string ApiVersion { get; set; }

        [JsonProperty("request_id")]
        public string RequestId { get; set; }
    }

}

