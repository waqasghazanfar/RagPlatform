using LocalRag.SyncState;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LocalRag.Web.Pages.Documents;

public sealed class DownloadModel(IUploadedDocumentStore documents) : PageModel
{
    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var document = await documents.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (document is null || document.Status == UploadedDocumentStatus.Deleting)
        {
            return NotFound();
        }

        return File(document.Content, "application/octet-stream", document.FileName);
    }
}
