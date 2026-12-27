using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace KompasDrawingTools;

internal sealed partial class AssemblyPage
{
    private string? searchFolder;

    private void FindLinks()
    {
        var data = composition;
        if (data == null || Busy || FromDisk) return;
        Run("Поиск моделей в папке сборки…", token => ModelLinkSearch.Find(data, token, searchFolder),
            search => OfferLinks(data, search, false), "Поиск остановлен.");
    }

    // Show the dialog while the page is still locked. Start the next operation
    // only after Run has finished and released its cancellation token.
    private void OfferLinks(AssemblyComposition data, ModelLinkSearch search, bool automatic)
    {
        if (closeAfter || data != composition || operation!.IsCancellationRequested) return;
        if (!search.Found && (automatic || search.Links.Count == 0))
        {
            if (search.Links.Count > 0)
                Message($"Не найдено файлов по связям · {search.Links.Count}. Верните недостающие модели в папку комплекта и повторите поиск. " +
                    (search.Skipped > 0 ? $"Недоступно при поиске · {search.Skipped}." : ""));
            else if (!automatic) Message("Нет потерянных связей с файлами моделей.");
            if (automatic) OfferSetup(data);
            return;
        }
        using var dialog = ProductionDialog.Links(data.Product.FileName, search);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            if (automatic) OfferSetup(data);
            return;
        }
        object selection = dialog.Tag;
        Post(() =>
        {
            if (closeAfter || Busy || composition != data) return;
            if (selection is string owner)
            {
                ReadComposition("Открытие подсборки", "Чтение подсборки…", token =>
                {
                    var session = preview.Worker.Connect();
                    return session.OpenAssembly(owner, token);
                }, search.Root);
                return;
            }
            if (selection is not Dictionary<LostModel, ModelCandidate> choices || choices.Count == 0 ||
                !ConfirmLayoutChanges("Восстановление связей")) return;
            Run("Проверка файлов и восстановление связей…", token =>
            {
                var session = preview.Worker.Connect();
                return session.RestoreLinks(data, search, choices, token);
            }, result =>
            {
                Display(result.Data,offerSetup:true);
                Message(result.Message, result.Error);
                if (result.Error && !closeAfter) ContentDialog.Inform(this, "Проверьте сборку", result.Message);
            }, "Восстановление отменено до изменения связей.");
        });
    }
}
