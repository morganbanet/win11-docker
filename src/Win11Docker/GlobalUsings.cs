// With both WinForms and WPF enabled the SDK leaves some namespaces out of the implicit usings
// (they clash with WPF names); the WinForms/engine code uses these.
global using System.IO;
global using System.Drawing;
global using System.Windows.Forms;
// Names that exist in both WinForms/System.Drawing and WPF: the non-WPF code means these.
global using Application = System.Windows.Forms.Application;
global using Color = System.Drawing.Color;
global using Image = System.Drawing.Image;
global using Brush = System.Drawing.Brush;
global using Point = System.Drawing.Point;
global using Size = System.Drawing.Size;
global using Rectangle = System.Drawing.Rectangle;
global using Path = System.IO.Path;
global using Button = System.Windows.Forms.Button;
global using CheckBox = System.Windows.Forms.CheckBox;
global using ComboBox = System.Windows.Forms.ComboBox;
global using Label = System.Windows.Forms.Label;
global using Control = System.Windows.Forms.Control;
global using MessageBox = System.Windows.Forms.MessageBox;
