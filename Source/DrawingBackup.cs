using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.ComTypes;

namespace KompasDrawingTools;

internal sealed partial class KompasDrawing
{
    // IText.Assign copies text runs, links and native symbols. Keep their
    // owner open through verification and all compensating operations.
    private sealed class DrawingBackup : IDisposable
    {
        private readonly ComDispatch owner;
        private readonly ITypeLib library;
        private readonly DrawingResult report;
        private readonly List<ComDispatch> copies = new();
        private ComDispatch? scratch;

        internal DrawingBackup(ComDispatch owner, ITypeLib library, DrawingResult report)
        {
            this.owner = owner;
            this.library = library;
            this.report = report;
        }

        internal void ReturnTo(ComDispatch original)
        {
            // Some v23 configurations make the invisible Add() document
            // active. Only take focus from our own scratch, never from a
            // third document the user may have switched to meanwhile.
            if (scratch == null || original.GetBool("Active")) return;
            using var app = owner.RequireObject("Application");
            using var current = app.GetObject("ActiveDocument");
            if (current != null && current.IsSameObject(scratch))
                original.Set("Active", true);
        }

        // Graph 1 in the hidden drawing is never a backup destination for
        // the edited organisation and signature fields (9, 110–115).
        internal ComDispatch StampBuffer() => AllocateText(1);

        internal ComDispatch Copy(ComDispatch original, int? cellId = null)
        {
            var destination = AllocateText(cellId);
            RequireSuccess(destination.Call("Assign", original),
                cellId.HasValue ? "копирование графы основной надписи" : "копирование прежних ТТ");
            return destination;
        }

        private ComDispatch AllocateText(int? cellId)
        {
            scratch ??= CreateHiddenDrawing(owner);
            ComDispatch destination;
            if (cellId.HasValue)
            {
                using var sheets = scratch.RequireObject("LayoutSheets");
                using var sheet = sheets.RequireObject("Item", 0);
                using var stamp = sheet.RequireObject("Stamp");
                destination = stamp.RequireObject("Text", cellId.Value);
            }
            else
            {
                using var copy = scratch.QueryInterface(ComDispatch.FindInterface(library, "IDrawingDocument"));
                using var demand = copy.RequireObject("TechnicalDemand");
                destination = demand.RequireObject("Text");
            }
            copies.Add(destination);
            return destination;
        }

        public void Dispose()
        {
            foreach (var text in copies)
                report.Cleanup("Освобождение временного текста", text.Dispose);
            if (scratch == null) return;
            report.Cleanup("Закрытие временного чертежа", () =>
                RequireSuccess(scratch.Call("Close", 0), "закрытие временного чертежа"));
            report.Cleanup("Освобождение временного чертежа", scratch.Dispose);
        }
    }
}
