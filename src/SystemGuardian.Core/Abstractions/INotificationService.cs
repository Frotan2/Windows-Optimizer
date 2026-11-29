namespace SystemGuardian.Core.Abstractions;

/// <summary>User-facing notifications (toast, tray, in-app). Kept minimal and injectable.</summary>
public interface INotificationService
{
    void Notify(string title, string message, NotificationSeverity severity = NotificationSeverity.Info);
    void ShowEmergencyStopAvailable();
}

public enum NotificationSeverity { Info, Success, Warning, Critical }
