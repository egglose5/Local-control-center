namespace LaserControl.Models
{
    /// <summary>
    /// Simple static class for sharing state between pages.
    /// NOT for production authentication - just simple control flow.
    /// Values reset when application restarts.
    /// </summary>
    public static class SharedState
    {
        // Authentication state
        public static bool IsAuthenticated { get; set; } = false;


        // You can add more shared variables as needed
        // public static int CurrentLaserId { get; set; }
        // public static bool LaserInUse { get; set; } = false;
    }
}