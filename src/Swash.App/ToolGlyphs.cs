namespace Swash.App;

static class ToolGlyphs
{
    // Stroke icons from the margin mockup, in a 24 viewbox. Draw them stroked, not filled.
    public const string Select = "M6,4 L11,20 L13.2,13.8 L19,12 Z";
    public const string Highlight = "M5,16 L13,8 L16,11 L8,19 H5 Z M4,20 H11";
    public const string Note = "M7,5 H15 L19,9 V19 H7 Z M15,5 V9 H19";
    public const string Draw = "M4,20 L8.2,18.9 L19,8.2 L15.8,5 L5.1,15.8 Z";
    public const string Sign = "M4,16 C7,10 9,18 12,15 C15,12 15,19 20,15";
    public const string Text = "M6,6 H18 M12,6 V18";
    public const string Checkbox = "M7,5 H17 A2,2 0 0 1 19,7 V17 A2,2 0 0 1 17,19 H7 A2,2 0 0 1 5,17 V7 A2,2 0 0 1 7,5 Z M8,12.5 L10.2,14.7 L16,9";
    public const string SignatureField = "M6,6 H18 A2,2 0 0 1 20,8 V16 A2,2 0 0 1 18,18 H6 A2,2 0 0 1 4,16 V8 A2,2 0 0 1 6,6 Z M7,14 C9,11 10,15 12,13.6";
    public const string ZoomOut = "M5,12 H19";
    public const string ZoomIn = "M5,12 H19 M12,5 V19";
    public const string Rotate = "M19,8 A7,7 0 1 1 17,4 M19,4 V8 H15";
    public const string Delete = "M4,7 H20 M9,7 V4.5 H15 V7 M6.5,7 L7.5,19 H16.5 L17.5,7 M10,10.5 V16 M14,10.5 V16";
    public const string Merge = "M9,3 H15 L19,7 V19 H9 Z M15,3 V7 H19 M5,7 V21 H15";
    public const string Find = "M16,11 A5,5 0 1 1 6,11 A5,5 0 1 1 16,11 M15,15 L19,19";
    public const string Undo = "M9,14 L4,9 L9,4 M4,9 H14.5 A5.5,5.5 0 0 1 20,14.5 A5.5,5.5 0 0 1 14.5,20 H11";
    public const string Redo = "M15,14 L20,9 L15,4 M20,9 H9.5 A5.5,5.5 0 0 0 4,14.5 A5.5,5.5 0 0 0 9.5,20 H13";
    public const string ChevronUp = "M6,15 L12,9 L18,15";
    public const string ChevronDown = "M6,9 L12,15 L18,9";
}
