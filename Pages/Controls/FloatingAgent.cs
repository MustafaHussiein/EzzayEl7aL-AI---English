// Pages/Controls/FloatingAgent.cs
// Puts the draggable voice-agent icon on EVERY page of the app (pushed pages, call page, map, chat ...)
// without touching each page: a page-handler hook wraps the content of a page in a Grid and adds the overlay on top.
// MainPage already contains its own overlay (AgentOverlay), so it is skipped.
using EzzayEl7aL.PageModels;
using Microsoft.Maui.Handlers;
using ILayout = Microsoft.Maui.ILayout;

namespace EzzayEl7aL.Pages.Controls
{
    public static class FloatingAgent
    {
        private const string HostId = "floating-agent-host";
        private static bool _installed;

        /// <summary>Call once, from MauiProgram (inside ConfigureMauiHandlers).</summary>
        public static void Install()
        {
            if (_installed) return;
            _installed = true;

            PageHandler.Mapper.AppendToMapping("FloatingVoiceAgent", (handler, view) =>
            {
                if (view is not ContentPage page) return;
                // not inside the mapping callback itself: changing Content there re-enters the handler
                page.Dispatcher.Dispatch(() => AttachTo(page));
            });
        }

        public static void AttachTo(ContentPage page)
        {
            try
            {
                if (page is EzzayEl7aL.Pages.MainPage) return;                 // has its own overlay
                if (page.Content == null) return;
                if (page.Content.ClassId == HostId) return;                    // already wrapped
                if (ContainsOverlay(page.Content)) return;

                var vm = EzzayEl7aL.Pages.ServiceHelper.GetService<VoiceAgentPageModel>();
                if (vm == null) return;

                var content = page.Content;
                page.Content = null;                                            // detach first: a view has one parent

                var host = new Grid { ClassId = HostId };
                host.Children.Add(content);

                var overlay = new VoiceAgentOverlay { ZIndex = 1000 };
                overlay.Initialize(vm);
                host.Children.Add(overlay);

                page.Content = host;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"FloatingAgent attach failed: {ex.Message}");
            }
        }

        private static bool ContainsOverlay(IView? view)
        {
            if (view is VoiceAgentOverlay) return true;
            if (view is ILayout layout)
                foreach (var child in layout)
                    if (ContainsOverlay(child)) return true;
            if (view is ContentView cv) return ContainsOverlay(cv.Content);
            if (view is ScrollView sv) return ContainsOverlay(sv.Content);
            return false;
        }
    }
}
