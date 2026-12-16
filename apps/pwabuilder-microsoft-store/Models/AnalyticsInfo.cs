namespace PWABuilder.MicrosoftStore.Models
{
    public class AnalyticsInfo
    {
        public string? platformId { get; set; } = null;
        public string? platformIdVersion { get; set; } = null;
        public string? correlationId { get; set; } = null; 
        public string? referrer { get; set; } = null;
        /// <summary>Transient browser identity; never included in package records or Azure Monitor events.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public string? VisitorId { get; set; }
    }
}
