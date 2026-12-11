namespace EseNT.Core.Redo.Internal;

/// <summary>Pages changed by replay, over the read-only file (redo.md 3.4). Pages not in the overlay are read from disk.</summary>
internal sealed class PageOverlay
{
    private readonly Dictionary<uint, PageImage> _pages = new();

    public int Count => _pages.Count;

    /// <summary>All overlay pages (pgno, image) for pagediff.</summary>
    public IEnumerable<KeyValuePair<uint, PageImage>> Entries => _pages;

    public bool TryGet(uint pgno, out PageImage? img) => _pages.TryGetValue(pgno, out img);

    /// <summary>Returns the overlay page, loading it from the file on first use.</summary>
    public PageImage Get(EseDatabase db, uint pgno)
    {
        if (!_pages.TryGetValue(pgno, out var img))
        {
            img = db.LoadPageForReplay(pgno);
            _pages[pgno] = img;
        }

        return img;
    }

    /// <summary>Overlay page bytes for the cursor; null when the page was never changed.</summary>
    public byte[]? BytesFor(uint pgno) => _pages.TryGetValue(pgno, out var img) ? img.ToBytes() : null;
}