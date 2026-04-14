namespace LaserControl.Services
{
    public sealed class WooApiOptions
    {
        public string BaseUrl { get; set; } = string.Empty;
        public string? Key { get; set; }
        public string? Secret { get; set; }

        public string? ResolvedKey => string.IsNullOrWhiteSpace(Key)
            ? Environment.GetEnvironmentVariable("WC_CONSUMER_KEY")
            : Key;

        public string? ResolvedSecret => string.IsNullOrWhiteSpace(Secret)
            ? Environment.GetEnvironmentVariable("WC_CONSUMER_SECRET")
            : Secret;

        public bool IsConfigured =>
            !string.IsNullOrWhiteSpace(BaseUrl) &&
            !string.IsNullOrWhiteSpace(ResolvedKey) &&
            !string.IsNullOrWhiteSpace(ResolvedSecret);
    }

    public sealed class AimsApiOptions
    {
        public string BaseUrl { get; set; } = string.Empty;
        public string Token { get; set; } = string.Empty;
        public string? RolesUrl { get; set; }
        public string? AccountsUrl { get; set; }
        public string? RoleAccountsUrl { get; set; }
        public string? LocationIds { get; set; }
        public int LookbackHours { get; set; } = 168;
        public bool EnableLaserBatchIngress { get; set; }

        public bool IsConfigured =>
            !string.IsNullOrWhiteSpace(BaseUrl) &&
            !string.IsNullOrWhiteSpace(Token);
    }
}
