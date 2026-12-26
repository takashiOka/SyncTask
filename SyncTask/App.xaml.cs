namespace SyncTask
{
    public partial class App : Application
    {
        private readonly Services.AttendanceReminderHost reminderHost;

        public App(Services.AttendanceReminderHost reminderHost)
        {
            this.reminderHost = reminderHost;
            InitializeComponent();
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var window = new Window(new MainPage()) { Title = "SyncTask" };
            window.Created += async (_, _) =>
            {
                if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window nativeWindow)
                {
                    try
                    {
                        await reminderHost.StartAsync(nativeWindow);
                    }
                    catch (Exception ex)
                    {
                        await window.Page!.DisplayAlertAsync("出勤簿通知", $"常駐処理を開始できませんでした: {ex.Message}", "OK");
                    }
                }
            };
            return window;
        }
    }
}
