using System;
using System.IO;

namespace KompasDrawingTools;

internal sealed class DrawingTarget
{
    internal readonly int Reference;
    internal readonly string PathName;
    internal readonly string Name;
    internal readonly string Marking;

    internal DrawingTarget(int reference, string path, string name, string marking)
    {
        Reference = reference;
        PathName = path;
        Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name;
        if (string.IsNullOrWhiteSpace(Name)) Name = "Чертёж без имени";
        Marking = marking.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    internal bool Matches(int reference, string path) => Reference == reference &&
        string.Equals(PathName, path, StringComparison.OrdinalIgnoreCase);

    internal bool SameDrawing(DrawingTarget other) => Matches(other.Reference, other.PathName) &&
        (PathName.Length != 0 || Name == other.Name);

    private string Location => PathName.Length == 0 ? Name + " · без сохранения · № " + Reference : PathName;
    internal string Description => Marking.Length == 0 ? Location : Marking + " · " + Location;
    internal string Caption => "Активный чертёж · " + Description;
}

internal sealed class DrawingConnectionException : UserInputException
{
    internal readonly string Caption;

    private DrawingConnectionException(string caption, string message) : base(message) => Caption = caption;

    internal static DrawingConnectionException Disconnected() => new("КОМПАС · нет подключения",
        "Откройте окно КОМПАС-3D v23 и нужный документ. Запускайте обе программы с одинаковыми правами.");

    internal static DrawingConnectionException? ForDocument(int? type) => type switch
    {
        1 => null,
        null => new("КОМПАС · нет активного документа", "Откройте чертёж в КОМПАСе."),
        4 or 5 => new("КОМПАС · активна модель",
            "Для работы с моделью перейдите в «Технологическую проработку». Для заполнения откройте чертёж."),
        _ => new("КОМПАС · активен другой документ", "Для заполнения откройте чертёж КОМПАСа (*.cdw).")
    };
}
