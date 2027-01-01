using EzzayEl7aL.Models;
using Message = EzzayEl7aL.Models.Message;

namespace EzzayEl7aL.Pages
{
    /// <summary>Chooses how each chat message is drawn: text, audio recording, video recording or file.</summary>
    public class MessageTemplateSelector : DataTemplateSelector
    {
        public DataTemplate? TextTemplate { get; set; }
        public DataTemplate? AudioTemplate { get; set; }
        public DataTemplate? VideoTemplate { get; set; }
        public DataTemplate? FileTemplate { get; set; }

        protected override DataTemplate OnSelectTemplate(object item, BindableObject container)
        {
            if (item is Message m)
            {
                if (m.Type == MessageType.Recording)
                    return (m.HasVideo ? VideoTemplate : AudioTemplate) ?? TextTemplate!;
                if (m.Type == MessageType.File)
                    return FileTemplate ?? TextTemplate!;
            }
            return TextTemplate!;
        }
    }
}
