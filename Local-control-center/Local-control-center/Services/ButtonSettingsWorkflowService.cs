using LaserControl.Models;

namespace LaserControl.Services
{
    public sealed class ButtonSettingsWorkflowService
    {
        private readonly ButtonSettingsService _buttonSettingsService;
        private readonly ActivityLogService _activityLogService;
        private readonly OperatorContextService _operatorContextService;

        public ButtonSettingsWorkflowService(
            ButtonSettingsService buttonSettingsService,
            ActivityLogService activityLogService,
            OperatorContextService operatorContextService)
        {
            _buttonSettingsService = buttonSettingsService;
            _activityLogService = activityLogService;
            _operatorContextService = operatorContextService;
        }

        public Task<ButtonSettings> GetAsync() => _buttonSettingsService.GetAsync();

        public async Task<WorkflowResult> SaveAsync(ButtonSettings settings)
        {
            await _buttonSettingsService.SaveAsync(settings);
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            await _activityLogService.LogAsync("ButtonSettingsUpdated", "Button settings saved", operatorContext.UserName, operatorContext.RemoteIp);
            return WorkflowResult.Ok("Button settings saved.");
        }
    }
}
