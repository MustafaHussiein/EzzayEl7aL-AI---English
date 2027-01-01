using Microsoft.Maui.Controls.Shapes;
using System.Diagnostics;

namespace EzzayEl7aL.Services
{
    /// <summary>
    /// In-app replacement for DisplayAlert. A native alert cannot be closed from code, so the voice agent could never
    /// answer it. This one is a normal page that AppDialog.Answer(true/false) can close ("OK", "Yes", "No" ...).
    /// Use: bool ok = await AppDialog.ShowAsync("Title", "Message", "OK", "Cancel");   (cancel = null -> single button)
    /// </summary>
    public static class AppDialog
    {
        internal static AppDialogPage? Current { get; set; }

        /// <summary>True while a dialog is on screen (the voice agent uses this to understand "نعم" / "لا" / "موافق").</summary>
        public static bool IsShowing => Current != null;

        public static Task<bool> ShowAsync(string title, string message, string accept = "OK", string? cancel = null)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                try
                {
                    Current?.Close(false);               // one dialog at a time
                    var page = new AppDialogPage(title, message, accept, cancel, tcs);
                    Current = page;

                    var nav = Shell.Current?.Navigation ?? Application.Current?.MainPage?.Navigation;
                    if (nav == null)
                    {
                        Current = null;
                        tcs.TrySetResult(false);
                        return;
                    }
                    await nav.PushModalAsync(page, false);
                }
                catch (Exception ex)
                {
                    Current = null;
                    tcs.TrySetResult(false);
                    Debug.WriteLine($"⚠️ AppDialog error: {ex.Message}");
                }
            });
            return tcs.Task;
        }

        /// <summary>Presses the dialog's confirm (true) or cancel (false) button.</summary>
        public static void Answer(bool accepted) =>
            MainThread.BeginInvokeOnMainThread(() => Current?.Close(accepted));
    }

    public sealed class AppDialogPage : ContentPage
    {
        private readonly TaskCompletionSource<bool> _tcs;
        private bool _closed;

        public AppDialogPage(string title, string message, string accept, string? cancel, TaskCompletionSource<bool> tcs)
        {
            _tcs = tcs;
            Shell.SetNavBarIsVisible(this, false);
            BackgroundColor = Color.FromArgb("#E6101418");

            var acceptButton = new Button
            {
                Text = accept,
                BackgroundColor = Color.FromArgb("#007ACC"),
                TextColor = Colors.White,
                CornerRadius = 10
            };
            acceptButton.Clicked += (_, _) => Close(true);

            var buttons = new Grid { ColumnSpacing = 12 };
            buttons.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            if (cancel != null)
            {
                buttons.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                var cancelButton = new Button
                {
                    Text = cancel,
                    BackgroundColor = Color.FromArgb("#E0E0E0"),
                    TextColor = Color.FromArgb("#222222"),
                    CornerRadius = 10
                };
                cancelButton.Clicked += (_, _) => Close(false);
                buttons.Add(cancelButton, 0, 0);
                buttons.Add(acceptButton, 1, 0);
            }
            else
            {
                buttons.Add(acceptButton, 0, 0);
            }

            var card = new Border
            {
                BackgroundColor = Colors.White,
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(16) },
                Padding = new Thickness(20),
                VerticalOptions = LayoutOptions.Center,
                Content = new VerticalStackLayout
                {
                    Spacing = 14,
                    Children =
                    {
                        new Label { Text = title, FontSize = 18, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#222222"), HorizontalTextAlignment = TextAlignment.Center },
                        new Label { Text = message, FontSize = 15, TextColor = Color.FromArgb("#444444"), HorizontalTextAlignment = TextAlignment.Center },
                        buttons
                    }
                }
            };

            Content = new Grid { Padding = new Thickness(28), Children = { card } };
        }

        internal async void Close(bool result)
        {
            if (_closed) return;
            _closed = true;
            if (ReferenceEquals(AppDialog.Current, this)) AppDialog.Current = null;
            try
            {
                if (Navigation.ModalStack.Contains(this)) await Navigation.PopModalAsync(false);
            }
            catch (Exception ex) { Debug.WriteLine($"⚠️ AppDialog close: {ex.Message}"); }
            _tcs.TrySetResult(result);
        }

        protected override bool OnBackButtonPressed()
        {
            Close(false);
            return true;
        }
    }

    /// <summary>
    /// Full-screen "incoming call" page. It is a normal page on the navigation stack, so it is still there when the
    /// user opens the app after the phone started ringing in the background (a native alert was lost in that case).
    /// </summary>
    public sealed class IncomingCallPage : ContentPage
    {
        private readonly Action _accept;
        private readonly Action _decline;
        private readonly Button _acceptButton;
        private readonly Button _declineButton;

        public IncomingCallPage(string caller, bool isVideo, Action accept, Action decline)
        {
            _accept = accept;
            _decline = decline;
            Shell.SetNavBarIsVisible(this, false);
            Shell.SetTabBarIsVisible(this, false);
            BackgroundColor = Color.FromArgb("#0F1114");

            _acceptButton = new Button
            {
                Text = "رد",
                BackgroundColor = Color.FromArgb("#2E9E4F"),
                TextColor = Colors.White,
                FontSize = 20,
                FontAttributes = FontAttributes.Bold,
                HeightRequest = 64,
                CornerRadius = 32
            };
            _declineButton = new Button
            {
                Text = "رفض",
                BackgroundColor = Color.FromArgb("#D32F2F"),
                TextColor = Colors.White,
                FontSize = 20,
                FontAttributes = FontAttributes.Bold,
                HeightRequest = 64,
                CornerRadius = 32
            };
            _acceptButton.Clicked += (_, _) => Press(true);
            _declineButton.Clicked += (_, _) => Press(false);

            var buttons = new Grid { ColumnSpacing = 20, Margin = new Thickness(0, 0, 0, 24) };
            buttons.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            buttons.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            buttons.Add(_declineButton, 0, 0);
            buttons.Add(_acceptButton, 1, 0);

            var info = new VerticalStackLayout
            {
                Spacing = 12,
                VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label { Text = isVideo ? "📹" : "📞", FontSize = 72, HorizontalOptions = LayoutOptions.Center },
                    new Label { Text = isVideo ? "مكالمة فيديو واردة" : "مكالمة صوتية واردة", FontSize = 20, TextColor = Color.FromArgb("#AEBAC1"), HorizontalTextAlignment = TextAlignment.Center },
                    new Label { Text = caller, FontSize = 30, FontAttributes = FontAttributes.Bold, TextColor = Colors.White, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation },
                    new Label { Text = "يمكنك أيضاً أن تقول: رد، أو: ارفض", FontSize = 13, TextColor = Color.FromArgb("#8696A0"), HorizontalTextAlignment = TextAlignment.Center }
                }
            };

            var root = new Grid { Padding = new Thickness(24), RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
            root.Add(info, 0, 0);
            root.Add(buttons, 0, 1);
            Content = root;
        }

        private void Press(bool accept)
        {
            _acceptButton.IsEnabled = false;      // no double taps
            _declineButton.IsEnabled = false;
            if (accept) _accept(); else _decline();
        }

        protected override bool OnBackButtonPressed()
        {
            Press(false);                          // back = decline
            return true;
        }
    }
}