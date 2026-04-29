using OpenTap;

namespace Keysight.OperatorPanel.Extended
{
    [Display("Session Parameter")]
    public class PanelParameter
    {
        [Display("External Name")]
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
    }
}