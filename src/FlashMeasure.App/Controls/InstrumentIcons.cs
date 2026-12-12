using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FlashMeasure.App.Controls;

/// <summary>industrial optical metrology style geometric vector icons (pure WPF primitives, zero Unicode fallbacks).</summary>
public static class InstrumentIcons
{
    public static readonly Brush Orange = Freeze("#EA8322");
    public static readonly Brush OrangeBright = Freeze("#F39534");
    public static readonly Brush DarkStroke = Freeze("#3A424D");
    public static readonly Brush BlueAccent = Freeze("#2C7FD0");
    public static readonly Brush GreenAccent = Freeze("#2E9B4B");
    public static readonly Brush LightGray = Freeze("#D9DEE5");
    public static readonly Brush White = Brushes.White;

    private static SolidColorBrush Freeze(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    public static Viewbox Create(string name, double size = 24, Brush? primary = null, Brush? secondary = null)
    {
        var c = new Canvas { Width = 32, Height = 32 };
        var p = primary ?? Orange;
        var s = secondary ?? DarkStroke;

        switch (name)
        {
            // ===== Main Menu Icons (instrument layout spec) =====
            case "menu-continuous":
                // L-shaped ruler frame + orange crosshair workpiece
                AddPath(c, "M4,6 V26 H28", p, 2.2);
                AddPath(c, "M4,11 H8 M4,16 H7 M4,21 H8 M10,26 V22 M16,26 V23 M22,26 V22", p, 1.6);
                AddRect(c, 11, 7, 13, 13, p, 1.8, Freeze("#33EA8322"));
                AddLine(c, 14, 13.5, 21, 13.5, White, 1.5);
                AddLine(c, 17.5, 10, 17.5, 17, White, 1.5);
                break;

            case "menu-setup":
                // L-shaped ruler + gear icon
                AddPath(c, "M4,6 V26 H28", p, 2.2);
                AddPath(c, "M4,12 H7 M4,18 H7 M11,26 V23 M17,26 V23 M23,26 V23", p, 1.5);
                AddEllipse(c, 18, 13, 5.2, 5.2, p, 2.2);
                AddEllipse(c, 18, 13, 2.0, 2.0, p, 1.4);
                AddPath(c, "M18,5.5 V8 M18,18 V20.5 M10.5,13 H13 M23,13 H25.5 M12.7,7.7 L14.5,9.5 M21.5,16.5 L23.3,18.3 M23.3,7.7 L21.5,9.5 M14.5,16.5 L12.7,18.3", p, 2.0);
                break;

            case "menu-stats":
                AddRect(c, 4, 6, 24, 20, p, 1.8);
                AddPath(c, "M6,20 L11,13 L15,17 L20,10 L26,15", p, 2.1);
                AddLine(c, 6, 12, 26, 12, Freeze("#66EA8322"), 1.0, dashed: true);
                break;

            case "menu-records":
                AddRect(c, 6, 5, 20, 22, p, 1.8);
                AddLine(c, 10, 11, 22, 11, p, 1.8);
                AddLine(c, 10, 16, 22, 16, p, 1.8);
                AddLine(c, 10, 21, 18, 21, p, 1.8);
                break;

            case "menu-help":
                // instrument layout spec Help tile icon (question mark in rounded emblem)
                AddEllipse(c, 16, 16, 11, 11, p, 2.0, Freeze("#22EA8322"));
                AddPath(c, "M12.5,12.5 A3.8,3.8 0 1,1 18.2,15.8 C16.8,16.7 16,17.5 16,19.2", p, 2.3);
                AddEllipse(c, 16, 22.8, 1.3, 1.3, p, 0, p);
                break;

            case "details-list":
                AddRect(c, 5, 5, 22, 22, s, 1.7, White);
                AddEllipse(c, 9.5, 11, 1.4, 1.4, BlueAccent, 0, BlueAccent);
                AddLine(c, 13, 11, 23, 11, s, 1.7);
                AddEllipse(c, 9.5, 16, 1.4, 1.4, GreenAccent, 0, GreenAccent);
                AddLine(c, 13, 16, 23, 16, s, 1.7);
                AddEllipse(c, 9.5, 21, 1.4, 1.4, Orange, 0, Orange);
                AddLine(c, 13, 21, 20, 21, s, 1.7);
                break;

            case "export-csv":
                AddRect(c, 4, 6, 18, 20, s, 1.7, White);
                AddLine(c, 4, 12, 22, 12, GreenAccent, 1.8);
                AddLine(c, 10, 12, 10, 26, s, 1.2);
                AddLine(c, 16, 12, 16, 26, s, 1.2);
                AddPath(c, "M19,19 H28 M24.5,15.5 L28,19 L24.5,22.5", BlueAccent, 2.2);
                break;

            case "menu-single":
                AddPath(c, "M5,6 V25 H26", p, 2.0);
                AddRect(c, 10, 9, 12, 11, p, 2.0);
                AddLine(c, 12, 14.5, 20, 14.5, p, 1.4, dashed: true);
                break;

            case "menu-auto":
                AddPath(c, "M5,6 V25 H26", p, 2.0);
                AddEllipse(c, 15, 15, 5.5, 5.5, p, 1.8);
                AddPath(c, "M22,6 L23.2,9.2 L26.5,10.2 L23.2,11.2 L22,14.5 L20.8,11.2 L17.5,10.2 L20.8,9.2 Z", OrangeBright, 0, OrangeBright);
                break;

            case "menu-integration":
                AddEllipse(c, 16, 8, 3.2, 3.2, p, 1.6);
                AddEllipse(c, 8, 22, 3.2, 3.2, p, 1.6);
                AddEllipse(c, 24, 22, 3.2, 3.2, p, 1.6);
                AddLine(c, 14, 11, 10, 19, p, 1.6);
                AddLine(c, 18, 11, 22, 19, p, 1.6);
                AddLine(c, 11.5, 22, 20.5, 22, p, 1.6);
                break;

            case "menu-security":
                AddEllipse(c, 11, 16, 5, 5, p, 2.0);
                AddPath(c, "M16,16 H27 M23,16 V21 M26.5,16 V19.5", p, 2.0);
                break;

            case "menu-options":
                AddPath(c, "M10,7 V25 M7,10 H13 M22,7 V25 M19,21 H25", p, 2.0);
                AddEllipse(c, 10, 15, 2.5, 2.5, p, 1.6, p);
                AddEllipse(c, 22, 12, 2.5, 2.5, p, 1.6, p);
                break;

            case "menu-sample":
                AddRect(c, 5, 8, 22, 16, p, 1.8);
                AddEllipse(c, 12, 16, 3.2, 3.2, p, 1.5);
                AddEllipse(c, 20, 16, 3.2, 3.2, p, 1.5);
                break;

            case "menu-power":
                AddPath(c, "M16,5 V15", p, 2.4);
                AddPath(c, "M10.5,9.5 A9,9 0 1,0 21.5,9.5", p, 2.4);
                break;

            // ===== Toolbar & Navigation Icons =====
            case "home":
                AddPath(c, "M5,16 L16,6 L27,16", BlueAccent, 2.2);
                AddPath(c, "M9,14 V26 H23 V14", s, 2.0);
                AddRect(c, 13.5, 18.5, 5, 7.5, BlueAccent, 1.4, Freeze("#332C7FD0"));
                break;

            case "folder":
                AddPath(c, "M4,9 H12 L14.5,12 H28 V25 H4 Z", Orange, 1.8, Freeze("#38EA8322"));
                break;

            case "save":
                AddPath(c, "M5,5 H23 L27,9 V27 H5 Z", BlueAccent, 1.8, Freeze("#222C7FD0"));
                AddRect(c, 9, 5, 11, 7, s, 1.4, White);
                AddRect(c, 9, 17, 14, 10, s, 1.4, White);
                break;

            case "image":
                AddRect(c, 4, 6, 24, 20, s, 1.8, White);
                AddEllipse(c, 11, 12, 2.4, 2.4, Orange, 0, Orange);
                AddPath(c, "M5,24 L12,16 L17,21 L22,15 L27,24 Z", GreenAccent, 0, Freeze("#AA2E9B4B"));
                break;

            case "fit":
                AddPath(c, "M5,11 V5 H11 M21,5 H27 V11 M27,21 V27 H21 M11,27 H5 V21", BlueAccent, 2.2);
                AddRect(c, 11, 11, 10, 10, s, 1.5);
                break;

            case "delete":
                AddLine(c, 8, 8, 24, 24, Freeze("#D83B3B"), 2.6);
                AddLine(c, 24, 8, 8, 24, Freeze("#D83B3B"), 2.6);
                break;

            case "undo":
                AddPath(c, "M12,10 L6,15 L12,20", BlueAccent, 2.2);
                AddPath(c, "M7,15 H19 A6,6 0 0,1 19,26 H14", BlueAccent, 2.2);
                break;

            case "redo":
                AddPath(c, "M20,10 L26,15 L20,20", BlueAccent, 2.2);
                AddPath(c, "M25,15 H13 A6,6 0 0,0 13,26 H18", BlueAccent, 2.2);
                break;

            case "magnifier":
                AddEllipse(c, 14, 14, 7.5, 7.5, BlueAccent, 2.2, Freeze("#222C7FD0"));
                AddLine(c, 19.5, 19.5, 27, 27, s, 2.8);
                AddLine(c, 11, 14, 17, 14, Orange, 1.5);
                AddLine(c, 14, 11, 14, 17, Orange, 1.5);
                break;

            case "zoom-in":
                AddEllipse(c, 14, 14, 7.5, 7.5, s, 2.0, Freeze("#182C7FD0"));
                AddLine(c, 19.5, 19.5, 26.5, 26.5, s, 2.6);
                AddLine(c, 10.5, 14, 17.5, 14, BlueAccent, 1.9);
                AddLine(c, 14, 10.5, 14, 17.5, BlueAccent, 1.9);
                break;

            case "zoom-out":
                AddEllipse(c, 14, 14, 7.5, 7.5, s, 2.0, Freeze("#182C7FD0"));
                AddLine(c, 19.5, 19.5, 26.5, 26.5, s, 2.6);
                AddLine(c, 10.5, 14, 17.5, 14, BlueAccent, 1.9);
                break;

            case "pan-hand":
                AddLine(c, 16, 5, 16, 27, s, 2.0);
                AddLine(c, 5, 16, 27, 16, s, 2.0);
                AddPath(c, "M12.5,8.5 L16,5 L19.5,8.5 M12.5,23.5 L16,27 L19.5,23.5 M8.5,12.5 L5,16 L8.5,19.5 M23.5,12.5 L27,16 L23.5,19.5", BlueAccent, 2.0);
                break;

            case "new-doc":
                AddPath(c, "M7,4 H19 L25,10 V28 H7 Z", s, 1.8, White);
                AddPath(c, "M19,4 V10 H25", s, 1.6);
                AddLine(c, 12, 18, 20, 18, GreenAccent, 2.0);
                AddLine(c, 16, 14, 16, 22, GreenAccent, 2.0);
                break;

            case "layers":
                AddPath(c, "M16,5 L27,11 L16,17 L5,11 Z", BlueAccent, 1.8, Freeze("#332C7FD0"));
                AddPath(c, "M5,16.5 L16,22.5 L27,16.5", s, 1.7);
                AddPath(c, "M5,21.5 L16,27.5 L27,21.5", BlueAccent, 1.7);
                break;

            case "cad-dxf":
                AddRect(c, 4, 6, 24, 20, BlueAccent, 1.8, Freeze("#182C7FD0"));
                AddLine(c, 7, 13, 25, 13, BlueAccent, 1.2, dashed: true);
                AddEllipse(c, 13, 19, 4, 4, Orange, 1.7);
                AddLine(c, 19, 16, 25, 22, s, 1.6);
                break;

            case "report-doc":
                AddRect(c, 6, 4, 20, 24, s, 1.8, White);
                AddLine(c, 10, 10, 22, 10, BlueAccent, 2.0);
                AddLine(c, 10, 15, 22, 15, s, 1.5);
                AddLine(c, 10, 20, 17, 20, s, 1.5);
                AddPath(c, "M18,21 L20.5,23.5 L25,18.5", GreenAccent, 2.0);
                break;

            case "table-grid":
                AddRect(c, 4, 6, 24, 20, s, 1.7, White);
                AddRect(c, 4, 6, 24, 6, BlueAccent, 0, Freeze("#332C7FD0"));
                AddLine(c, 4, 12, 28, 12, s, 1.3);
                AddLine(c, 4, 19, 28, 19, s, 1.1);
                AddLine(c, 13, 12, 13, 26, s, 1.1);
                AddLine(c, 21, 12, 21, 26, s, 1.1);
                break;

            case "polar-plot":
                AddEllipse(c, 16, 16, 10.5, 10.5, s, 1.5);
                AddEllipse(c, 16, 16, 6.5, 6.5, Freeze("#D83B3B"), 1.6);
                AddLine(c, 4, 16, 28, 16, Freeze("#8A94A3"), 1.0);
                AddLine(c, 16, 4, 16, 28, Freeze("#8A94A3"), 1.0);
                break;

            // ===== instrument layout spec Bottom Hardware Control Icons =====
            case "hw-play":
                AddPath(c, "M9,6 L26,16 L9,26 Z", GreenAccent, 1.4, GreenAccent);
                break;

            case "hw-stop":
                AddRect(c, 8, 8, 16, 16, Freeze("#D63636"), 1.4, Freeze("#D63636"));
                break;

            case "hw-lens-high":
                // instrument single-tree high-precision magnification frame
                AddPath(c, "M5,11 V5 H11 M21,5 H27 V11 M27,21 V27 H21 M11,27 H5 V21", s, 1.8);
                AddPath(c, "M16,8 L22,19 H10 Z", s, 1.4, s);
                AddLine(c, 16, 19, 16, 24, s, 2.2);
                break;

            case "hw-lens-wide":
                // instrument 3-trees wide-FOV magnification frame
                AddPath(c, "M5,11 V5 H11 M21,5 H27 V11 M27,21 V27 H21 M11,27 H5 V21", s, 1.8);
                AddPath(c, "M10,12 L13,20 H7 Z", s, 1.0, s);
                AddPath(c, "M16,10 L19.5,20 H12.5 Z", s, 1.0, s);
                AddPath(c, "M22,12 L25,20 H19 Z", s, 1.0, s);
                AddLine(c, 10, 20, 10, 23.5, s, 1.5);
                AddLine(c, 16, 20, 16, 23.5, s, 1.5);
                AddLine(c, 22, 20, 22, 23.5, s, 1.5);
                break;

            case "hw-stage-xy":
                AddPath(c, "M7,21 H25 L28,25 H4 Z", s, 1.5, Freeze("#223A424D"));
                AddLine(c, 8, 13, 24, 13, GreenAccent, 2.2);
                AddPath(c, "M12,9.5 L8,13 L12,16.5 M20,9.5 L24,13 L20,16.5", GreenAccent, 2.0);
                break;

            case "hw-stage-z":
                AddLine(c, 11, 6, 11, 26, GreenAccent, 2.2);
                AddPath(c, "M7.5,10 L11,6 L14.5,10 M7.5,22 L11,26 L14.5,22", GreenAccent, 2.0);
                AddPath(c, "M16,20 H27 L29,25 H14 Z", s, 1.6, Freeze("#223A424D"));
                break;

            case "hw-stage-theta":
                AddEllipse(c, 16, 17, 7.5, 7.5, s, 1.6);
                AddPath(c, "M9,11 A10,10 0 0,1 23,11", GreenAccent, 2.2);
                AddPath(c, "M20,7.5 L23.5,11.2 L19.2,12.8", GreenAccent, 1.8);
                AddEllipse(c, 16, 17, 2.0, 2.0, GreenAccent, 0, GreenAccent);
                break;

            case "hw-af":
                // instrument bold magenta AF letters
                var afBrush = Freeze("#C21882");
                AddPath(c, "M4,24 L9.5,8 L15,24 M6.2,19 H12.8", afBrush, 2.5);
                AddPath(c, "M18.5,24 V8 H28 M18.5,15.5 H26", afBrush, 2.5);
                break;

            case "hw-light":
                // instrument illuminated cone dome lamp
                AddPath(c, "M10,7 H22 L28,25 H4 Z", Orange, 1.5, Freeze("#55F4C430"));
                AddRect(c, 10, 5, 12, 4, s, 1.4, s);
                AddLine(c, 6, 25, 26, 25, s, 1.8);
                break;

            case "hw-capture":
                // instrument camera body + blue plus badge
                AddRect(c, 4, 9, 20, 15, s, 1.8, Freeze("#223A424D"));
                AddPath(c, "M9,9 L11,6 H17 L19,9", s, 1.6);
                AddEllipse(c, 14, 16.5, 4.2, 4.2, s, 1.7, White);
                AddLine(c, 22, 23, 29, 23, BlueAccent, 2.4);
                AddLine(c, 25.5, 19.5, 25.5, 26.5, BlueAccent, 2.4);
                break;

            case "hw-device":
                AddRect(c, 5, 6, 22, 14, s, 1.8, White);
                AddLine(c, 10, 20, 10, 26, BlueAccent, 2.2);
                AddLine(c, 22, 20, 22, 26, BlueAccent, 2.2);
                AddLine(c, 7, 26, 25, 26, s, 1.8);
                AddEllipse(c, 16, 13, 3.2, 3.2, BlueAccent, 1.8);
                break;

            case "tolerance":
                AddLine(c, 9, 12, 23, 12, White, 2.2);
                AddLine(c, 16, 6, 16, 18, White, 2.2);
                AddLine(c, 9, 24, 23, 24, White, 2.2);
                break;

            case "overview":
                AddRect(c, 5, 6, 22, 20, White, 1.8);
                AddLine(c, 9, 11, 23, 11, White, 1.6);
                AddLine(c, 9, 16, 23, 16, White, 1.6);
                AddLine(c, 9, 21, 19, 21, White, 1.6);
                break;

            case "menu-bars":
                AddLine(c, 5, 9, 27, 9, s, 2.4);
                AddLine(c, 5, 16, 27, 16, s, 2.4);
                AddLine(c, 5, 23, 27, 23, s, 2.4);
                break;

            // ===== Measurement Tool Icons (instrument layout spec) =====
            case "tool-circle":
                AddEllipse(c, 16, 16, 10, 10, Orange, 2.4);
                AddLine(c, 8, 16, 24, 16, s, 1.5);
                AddPath(c, "M10.5,13.5 L8,16 L10.5,18.5 M21.5,13.5 L24,16 L21.5,18.5", s, 1.5);
                break;

            case "tool-distance":
                AddLine(c, 7, 7, 7, 25, Orange, 2.2);
                AddLine(c, 25, 7, 25, 25, Orange, 2.2);
                AddLine(c, 9, 16, 23, 16, s, 1.6);
                AddPath(c, "M12,13 L9,16 L12,19 M20,13 L23,16 L20,19", s, 1.5);
                break;

            case "tool-line-line":
                AddLine(c, 5, 9, 24, 9, Orange, 2.6);
                AddLine(c, 5, 23, 24, 23, Orange, 2.6);
                AddLine(c, 26, 9, 26, 23, s, 1.5);
                AddPath(c, "M23.8,12 L26,9 L28.2,12 M23.8,20 L26,23 L28.2,20", s, 1.4);
                break;

            case "tool-circle-circle":
                AddEllipse(c, 10, 18, 6.2, 6.2, Orange, 2.2);
                AddEllipse(c, 22, 18, 6.2, 6.2, Orange, 2.2);
                AddLine(c, 10, 18, 10, 8, s, 1.2);
                AddLine(c, 22, 18, 22, 8, s, 1.2);
                AddLine(c, 10, 10, 22, 10, s, 1.6);
                AddPath(c, "M12.5,8 L10,10 L12.5,12 M19.5,8 L22,10 L19.5,12", s, 1.3);
                break;

            case "tool-circle-line":
                AddEllipse(c, 12, 19, 6.5, 6.5, Orange, 2.2);
                AddLine(c, 24, 7, 24, 26, Orange, 2.4);
                AddLine(c, 12, 19, 12, 9, s, 1.2);
                AddLine(c, 12, 11, 24, 11, s, 1.5);
                AddPath(c, "M14.5,9 L12,11 L14.5,13 M21.5,9 L24,11 L21.5,13", s, 1.3);
                break;

            case "tool-line-point":
                AddLine(c, 5, 9, 27, 9, Orange, 2.6);
                AddEllipse(c, 16, 24, 2.6, 2.6, BlueAccent, 1.8, White);
                AddLine(c, 16, 11, 16, 21, s, 1.5);
                AddPath(c, "M13.5,13.5 L16,11 L18.5,13.5 M13.5,18.5 L16,21 L18.5,18.5", s, 1.3);
                break;

            case "tool-point-point":
                AddEllipse(c, 8, 22, 2.8, 2.8, Orange, 1.8, White);
                AddEllipse(c, 24, 10, 2.8, 2.8, Orange, 1.8, White);
                AddLine(c, 10.5, 20.1, 21.5, 11.9, s, 1.6);
                AddPath(c, "M11.5,17 L10.2,20.2 L13.8,20.1 M18.5,11.9 L21.8,11.8 L20.5,15", s, 1.3);
                break;

            case "tool-circle-point":
                AddEllipse(c, 11, 17, 6.5, 6.5, Orange, 2.2);
                AddEllipse(c, 25, 17, 2.6, 2.6, BlueAccent, 1.8, White);
                AddLine(c, 11, 17, 11, 8, s, 1.1);
                AddLine(c, 25, 14, 25, 8, s, 1.1);
                AddLine(c, 11, 9.5, 25, 9.5, s, 1.5);
                AddPath(c, "M13.5,7.5 L11,9.5 L13.5,11.5 M22.5,7.5 L25,9.5 L22.5,11.5", s, 1.3);
                break;

            case "tool-arc":
                AddPath(c, "M9,23 A11,11 0 1,1 25,13", Orange, 2.4);
                AddLine(c, 16, 16, 10, 9, s, 1.6);
                AddPath(c, "M13,9.5 L10,9 L10.5,12", s, 1.4);
                AddEllipse(c, 16, 16, 1.8, 1.8, s, 0, s);
                break;

            case "tool-angle":
                AddLine(c, 6, 24, 26, 24, Orange, 2.4);
                AddLine(c, 6, 24, 24, 8, Orange, 2.4);
                AddPath(c, "M18,24 A12,12 0 0,0 14.5,16.5", s, 1.6);
                break;

            case "tool-coord":
                AddLine(c, 7, 25, 27, 25, BlueAccent, 2.0);
                AddLine(c, 7, 25, 7, 5, BlueAccent, 2.0);
                AddPath(c, "M24,22.5 L27,25 L24,27.5 M4.5,8 L7,5 L9.5,8", BlueAccent, 1.6);
                AddEllipse(c, 19, 13, 2.5, 2.5, Orange, 0, Orange);
                AddLine(c, 19, 13, 19, 25, Orange, 1.2, dashed: true);
                AddLine(c, 7, 13, 19, 13, Orange, 1.2, dashed: true);
                break;

            case "tool-line":
                AddLine(c, 6, 24, 26, 8, Orange, 2.6);
                AddEllipse(c, 6, 24, 2.2, 2.2, s, 0, s);
                AddEllipse(c, 26, 8, 2.2, 2.2, s, 0, s);
                break;

            case "tool-point":
                AddLine(c, 6, 22, 26, 22, Orange, 2.2);
                AddLine(c, 16, 6, 16, 20, s, 1.4, dashed: true);
                AddEllipse(c, 16, 22, 3.2, 3.2, BlueAccent, 1.6, White);
                break;

            case "tool-width":
                AddLine(c, 6, 8, 26, 8, Orange, 2.4);
                AddLine(c, 6, 24, 26, 24, Orange, 2.4);
                AddLine(c, 11, 10, 11, 22, s, 1.4);
                AddLine(c, 16, 10, 16, 22, s, 1.4);
                AddLine(c, 21, 10, 21, 22, s, 1.4);
                break;

            case "tool-centerline":
                AddLine(c, 5, 8, 27, 8, s, 2.0);
                AddLine(c, 5, 24, 27, 24, s, 2.0);
                AddLine(c, 5, 16, 27, 16, Orange, 2.4, dashed: true);
                break;

            case "tool-pitch":
                AddPath(c, "M3,23 H7 V13 H12 V23 H17 V13 H22 V23 H29", Orange, 2.2);
                AddLine(c, 7, 8, 27, 8, BlueAccent, 1.6);
                AddPath(c, "M9.5,6 L7,8 L9.5,10 M24.5,6 L27,8 L24.5,10", BlueAccent, 1.3);
                break;

            case "tool-circular-pitch":
                AddEllipse(c, 16, 16, 9.5, 9.5, Orange, 2.0, null, dashed: true);
                AddEllipse(c, 16, 16, 2.2, 2.2, s, 0, s);
                AddPath(c, "M16,3.5 V7.5 M16,24.5 V28.5 M3.5,16 H7.5 M24.5,16 H28.5 M7.2,7.2 L10,10 M22,22 L24.8,24.8 M24.8,7.2 L22,10 M10,22 L7.2,24.8", Orange, 2.2);
                AddPath(c, "M20,7.5 A9.5,9.5 0 0,1 24.5,12", BlueAccent, 2.2);
                break;

            case "menu-recognition":
                AddRect(c, 4, 6, 11, 11, p, 1.8);
                AddEllipse(c, 22, 11.5, 5.5, 5.5, p, 1.8);
                AddPath(c, "M10,25 L16,18 L22,25 Z", p, 1.8);
                AddLine(c, 6, 27, 26, 27, p, 1.4, dashed: true);
                break;

            case "tool-midpoint":
                AddLine(c, 6, 22, 26, 10, s, 1.6, dashed: true);
                AddEllipse(c, 6, 22, 2.4, 2.4, s, 0, s);
                AddEllipse(c, 26, 10, 2.4, 2.4, s, 0, s);
                AddEllipse(c, 16, 16, 3.6, 3.6, Orange, 1.8, White);
                break;

            case "tool-intersection":
                AddLine(c, 5, 24, 27, 8, s, 1.8);
                AddLine(c, 5, 8, 27, 24, s, 1.8);
                AddEllipse(c, 16, 16, 3.6, 3.6, Orange, 2.0, White);
                break;

            case "tool-parallel":
                AddLine(c, 5, 22, 23, 8, s, 1.8);
                AddLine(c, 9, 26, 27, 12, Orange, 2.4);
                break;

            case "tool-perp":
                AddLine(c, 5, 24, 27, 24, s, 2.0);
                AddLine(c, 16, 6, 16, 24, Orange, 2.4);
                AddPath(c, "M16,19 H21 V24", s, 1.3);
                break;

            case "tool-center":
                AddEllipse(c, 16, 16, 10, 10, s, 1.6, null, dashed: true);
                AddLine(c, 11, 16, 21, 16, Orange, 2.2);
                AddLine(c, 16, 11, 16, 21, Orange, 2.2);
                break;

            case "tool-tangent-line":
                AddEllipse(c, 10, 19, 5.5, 5.5, s, 1.8);
                AddEllipse(c, 22, 16, 4.5, 4.5, s, 1.8);
                AddLine(c, 4, 14, 28, 10, Orange, 2.4);
                break;

            case "tool-tangent-circle":
                AddLine(c, 5, 25, 27, 25, s, 1.8);
                AddLine(c, 5, 25, 19, 6, s, 1.8);
                AddEllipse(c, 19.5, 18.5, 6.2, 6.2, Orange, 2.2);
                break;

            case "tool-template":
                AddPath(c, "M6,12 V6 H12 M20,6 H26 V12 M26,20 V26 H20 M12,26 H6 V20", Orange, 2.4);
                AddRect(c, 11, 11, 10, 10, BlueAccent, 1.6);
                break;

            case "tool-datum":
                AddLine(c, 7, 24, 26, 24, Orange, 2.2);
                AddLine(c, 7, 24, 7, 6, Orange, 2.2);
                AddPath(c, "M23,21.5 L26,24 L23,26.5 M4.5,9 L7,6 L9.5,9", Orange, 1.6);
                AddEllipse(c, 7, 24, 2.5, 2.5, s, 0, s);
                break;

            case "tool-calib":
                AddRect(c, 5, 7, 22, 18, p, 1.8);
                AddEllipse(c, 10, 12, 1.6, 1.6, p, 0, p);
                AddEllipse(c, 16, 12, 1.6, 1.6, p, 0, p);
                AddEllipse(c, 22, 12, 1.6, 1.6, p, 0, p);
                AddEllipse(c, 10, 20, 1.6, 1.6, p, 0, p);
                AddEllipse(c, 16, 20, 1.6, 1.6, p, 0, p);
                AddEllipse(c, 22, 20, 1.6, 1.6, p, 0, p);
                break;

            case "tool-library":
                AddRect(c, 5, 5, 9, 9, p, 1.8);
                AddRect(c, 18, 5, 9, 9, p, 1.8);
                AddRect(c, 5, 18, 9, 9, p, 1.8);
                AddRect(c, 18, 18, 9, 9, p, 1.8);
                break;

            // ===== instrument layout spec Calculation & Page 4-109 GD&T Icons =====
            case "tool-formula":
                AddRect(c, 4, 4, 24, 24, s, 1.6, White);
                AddLine(c, 8, 11, 14, 11, Orange, 2.0); AddLine(c, 11, 8, 11, 14, Orange, 2.0);
                AddLine(c, 18, 11, 24, 11, Orange, 2.0);
                AddLine(c, 8.5, 19.5, 13.5, 24.5, Orange, 2.0); AddLine(c, 13.5, 19.5, 8.5, 24.5, Orange, 2.0);
                AddLine(c, 18, 22, 24, 22, Orange, 2.0);
                AddEllipse(c, 21, 19.2, 1.1, 1.1, Orange, 0, Orange);
                AddEllipse(c, 21, 24.8, 1.1, 1.1, Orange, 0, Orange);
                break;

            case "tool-straightness":
                AddRect(c, 4, 8, 24, 16, s, 1.6, White);
                AddLine(c, 8, 16, 24, 16, Orange, 2.4);
                break;

            case "tool-circularity":
                AddRect(c, 4, 8, 24, 16, s, 1.6, White);
                AddEllipse(c, 16, 16, 5.5, 5.5, Orange, 2.2);
                break;

            case "tool-parallelism":
                AddRect(c, 4, 8, 24, 16, s, 1.6, White);
                AddLine(c, 11.5, 21.5, 16.5, 10.5, Orange, 2.2);
                AddLine(c, 16.5, 21.5, 21.5, 10.5, Orange, 2.2);
                break;

            case "tool-perpendicularity":
                AddRect(c, 4, 8, 24, 16, s, 1.6, White);
                AddLine(c, 9, 21, 23, 21, Orange, 2.2);
                AddLine(c, 16, 10.5, 16, 21, Orange, 2.2);
                break;

            case "tool-position":
                AddRect(c, 4, 8, 24, 16, s, 1.6, White);
                AddEllipse(c, 16, 16, 4.2, 4.2, Orange, 1.9);
                AddLine(c, 9.5, 16, 22.5, 16, Orange, 1.7);
                AddLine(c, 16, 9.5, 16, 22.5, Orange, 1.7);
                break;

            case "tool-concentricity":
                AddRect(c, 4, 8, 24, 16, s, 1.6, White);
                AddEllipse(c, 16, 16, 5.8, 5.8, Orange, 1.9);
                AddEllipse(c, 16, 16, 2.6, 2.6, Orange, 1.9);
                break;

            case "tool-symmetry":
                AddRect(c, 4, 8, 24, 16, s, 1.6, White);
                AddLine(c, 11, 11.5, 21, 11.5, Orange, 2.0);
                AddLine(c, 8, 16, 24, 16, Orange, 2.2);
                AddLine(c, 11, 20.5, 21, 20.5, Orange, 2.0);
                break;

            case "tool-multi":
                AddRect(c, 4, 6, 11, 9, Orange, 1.8, Freeze("#22EA8322"));
                AddRect(c, 17, 6, 11, 9, BlueAccent, 1.8, Freeze("#222C7FD0"));
                AddRect(c, 4, 17, 11, 9, GreenAccent, 1.8, Freeze("#222E9B4B"));
                AddRect(c, 17, 17, 11, 9, Orange, 1.8, Freeze("#22EA8322"));
                break;

            case "tool-extreme":
                AddRect(c, 5, 6, 22, 20, s, 1.3);
                AddPath(c, "M7,23 Q16,7 25,23", s, 1.8);
                AddEllipse(c, 16, 15, 2.8, 2.8, Orange, 1.8, Orange);
                AddLine(c, 7, 11, 25, 11, Orange, 1.2, dashed: true);
                break;

            case "tool-combine-line":
                AddLine(c, 4, 16, 12, 16, s, 2.4);
                AddLine(c, 20, 16, 28, 16, s, 2.4);
                AddLine(c, 12, 16, 20, 16, Orange, 2.2, dashed: true);
                AddEllipse(c, 8, 16, 2, 2, Orange, 0, Orange);
                AddEllipse(c, 24, 16, 2, 2, Orange, 0, Orange);
                break;

            case "tool-combine-circle":
                AddPath(c, "M7,14 A9,9 0 0,1 18,7", s, 2.2);
                AddPath(c, "M25,18 A9,9 0 0,1 14,25", s, 2.2);
                AddEllipse(c, 16, 16, 9, 9, Orange, 1.5, dashed: true);
                AddEllipse(c, 16, 16, 2, 2, Orange, 0, Orange);
                break;

            case "tool-corner-r":
                AddPath(c, "M7,25 V14 A7,7 0 0,1 14,7 H25", s, 2.0);
                AddPath(c, "M7,14 A7,7 0 0,1 14,7", Orange, 2.8);
                AddLine(c, 14, 14, 9.2, 9.2, Orange, 1.6);
                AddEllipse(c, 14, 14, 1.8, 1.8, Orange, 0, Orange);
                break;

            case "tool-chamfer":
                AddPath(c, "M7,25 V14 L14,7 H25", s, 2.0);
                AddLine(c, 7, 14, 14, 7, Orange, 2.8);
                AddPath(c, "M7,14 V7 H14", BlueAccent, 1.2);
                break;

            case "tool-slot":
                AddPath(c, "M11,10 H21 A6,6 0 0,1 21,22 H11 A6,6 0 0,1 11,10 Z", Orange, 2.2, Freeze("#22EA8322"));
                AddLine(c, 11, 16, 21, 16, s, 1.5);
                AddEllipse(c, 11, 16, 1.8, 1.8, BlueAccent, 0, BlueAccent);
                AddEllipse(c, 21, 16, 1.8, 1.8, BlueAccent, 0, BlueAccent);
                break;

            case "tool-area":
                AddPath(c, "M7,12 L15,6 L25,11 L23,24 L9,25 Z", Orange, 2.2, Freeze("#44EA8322"));
                AddLine(c, 11, 16, 21, 16, s, 1.1, dashed: true);
                AddLine(c, 16, 11, 16, 21, s, 1.1, dashed: true);
                break;

            case "tool-profile":
                AddRect(c, 4, 8, 24, 16, s, 1.6, White);
                AddPath(c, "M9,20 A7,7 0 0,1 23,20 Z", Orange, 2.0, Freeze("#22EA8322"));
                break;

            default:
                AddRect(c, 6, 6, 20, 20, p, 2);
                break;
        }

        return new Viewbox { Width = size, Height = size, Child = c, Stretch = Stretch.Uniform };
    }

    private static void AddLine(Canvas c, double x1, double y1, double x2, double y2, Brush stroke, double thickness, bool dashed = false)
    {
        var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = stroke, StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        if (dashed) line.StrokeDashArray = [2.2, 1.8];
        c.Children.Add(line);
    }

    private static void AddRect(Canvas c, double x, double y, double w, double h, Brush stroke, double thickness, Brush? fill = null)
    {
        var rect = new Rectangle { Width = w, Height = h, Stroke = stroke, StrokeThickness = thickness, Fill = fill ?? Brushes.Transparent };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        c.Children.Add(rect);
    }

    private static void AddEllipse(Canvas c, double cx, double cy, double rx, double ry, Brush stroke, double thickness, Brush? fill = null, bool dashed = false)
    {
        var e = new Ellipse { Width = rx * 2, Height = ry * 2, Stroke = stroke, StrokeThickness = thickness, Fill = fill ?? Brushes.Transparent };
        if (dashed) e.StrokeDashArray = [2.2, 1.8];
        Canvas.SetLeft(e, cx - rx);
        Canvas.SetTop(e, cy - ry);
        c.Children.Add(e);
    }

    private static void AddPath(Canvas c, string data, Brush stroke, double thickness, Brush? fill = null)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Stroke = thickness > 0 ? stroke : null,
            StrokeThickness = thickness,
            Fill = fill ?? Brushes.Transparent,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        c.Children.Add(path);
    }
}
