using Microsoft.AspNetCore.Components.Authorization;

namespace LaserControl.Services
{
    public sealed class OperatorContextService
    {
        private readonly AuthenticationStateProvider _authenticationStateProvider;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public OperatorContextService(
            AuthenticationStateProvider authenticationStateProvider,
            IHttpContextAccessor httpContextAccessor)
        {
            _authenticationStateProvider = authenticationStateProvider;
            _httpContextAccessor = httpContextAccessor;
        }

        public async Task<OperatorContext> GetCurrentAsync()
        {
            var httpContext = _httpContextAccessor.HttpContext;
            if (httpContext?.User?.Identity?.IsAuthenticated == true)
            {
                return new OperatorContext
                {
                    UserName = httpContext.User.Identity?.Name ?? "Operator",
                    RemoteIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"
                };
            }

            var authState = await _authenticationStateProvider.GetAuthenticationStateAsync();
            return new OperatorContext
            {
                UserName = authState.User.Identity?.Name ?? "Operator",
                RemoteIp = httpContext?.Connection.RemoteIpAddress?.ToString() ?? "unknown"
            };
        }
    }

    public sealed class OperatorContext
    {
        public string UserName { get; set; } = "Operator";
        public string RemoteIp { get; set; } = "unknown";
    }
}
