// ImageCrystal modifications by xenon, 2026-10-18; see NOTICE.ImageCrystal.txt.
/*
Derived from ImageGlass v9, Copyright (C) 2010 - 2026 DUONG DIEU PHAP.
ImageCrystal modifications, 2026. GPL-3.0-or-later; see LICENSE.
*/
using ImageGlass.Base.Photoing.Codecs;

namespace ImageGlass.Base.Services;

/// <summary>A folder snapshot with optional, finite neighbour preloading.</summary>
public class NeighbourImageCache : IDisposable
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _decodeGate = new(1, 1);
    private readonly List<IgPhoto> _images = [];
    private HashSet<string> _singleFrameFormats = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _preloadCancellation;
    private Task _preloadTask = Task.CompletedTask;
    private IgPhoto? _current;
    private IgPhoto? _loadingImage;
    private bool _disposeLoadingImage;
    private bool _disposed;
    private int _maxQueue;

    public CodecReadOptions ReadOptions { get; set; } = new();
    public List<string> DistinctDirs { get; set; } = [];
    public HashSet<string> SingleFrameFormats
    {
        get => _singleFrameFormats;
        set => _singleFrameFormats = value is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : value.Comparer.Equals(StringComparer.OrdinalIgnoreCase)
                ? value
                : new HashSet<string>(value, StringComparer.OrdinalIgnoreCase);
    }
    public int MaxImageDimensionToCache { get; set; }
    public float MaxFileSizeInMbToCache { get; set; }
    public event EventHandler<EventArgs>? OnFinishLoadingImage;
    public int Length { get { lock (_sync) return _images.Count; } }
    public List<string> FilePaths { get { lock (_sync) return _images.Select(x => x.FilePath).ToList(); } }

    /// <summary>Neighbours per direction. Zero cancels preloading and keeps only the current image.</summary>
    public int MaxQueue
    {
        get { lock (_sync) return _maxQueue; }
        set
        {
            lock (_sync)
            {
                _maxQueue = Math.Clamp(value, 0, 10);
                CancelPreloading();
                if (_maxQueue == 0)
                    foreach (var image in _images.Where(x => x != _current)) DisposeOrDeferLocked(image);
            }
        }
    }

    public NeighbourImageCache(IEnumerable<string>? list = null)
    {
        if (list != null) Add(list);
    }

    private void CancelPreloading() => _preloadCancellation?.Cancel();
    private IgPhoto? At(int index) => index >= 0 && index < _images.Count ? _images[index] : null;

    private void DisposeOrDeferLocked(IgPhoto image)
    {
        if (ReferenceEquals(image, _loadingImage))
        {
            _disposeLoadingImage = true;
            image.CancelLoading();
            return;
        }
        image.Dispose();
    }

    public async Task<IgPhoto?> GetAsync(int index, bool useCache = true, CancellationTokenSource? tokenSrc = null)
    {
        var token = tokenSrc?.Token ?? CancellationToken.None;
        token.ThrowIfCancellationRequested();
        IgPhoto? image;
        lock (_sync)
        {
            if (_disposed) return null;
            image = At(index);
            if (image == null) return null;
            CancelPreloading();
            _current = image;
            if (_maxQueue == 0)
                foreach (var previous in _images.Where(x => x != image)) DisposeOrDeferLocked(previous);
        }
        int currentIndex;
        await _decodeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            bool needsLoad;
            CodecReadOptions readOptions;
            lock (_sync)
            {
                if (_disposed || !_images.Contains(image)) return null;
                if (!useCache) image.Unload();
                needsLoad = !image.IsDone || (image.Error == null && image.ImgData.IsImageNull);
                readOptions = ReadOptions with
                {
                    FirstFrameOnly = _singleFrameFormats.Contains(image.Extension),
                };
                if (needsLoad)
                {
                    _loadingImage = image;
                    _disposeLoadingImage = false;
                }
            }
            if (needsLoad)
            {
                try
                {
                    await image.LoadAsync(readOptions, tokenSrc).ConfigureAwait(false);
                }
                finally
                {
                    lock (_sync)
                    {
                        var dispose = _disposeLoadingImage || _disposed || !_images.Contains(image) || token.IsCancellationRequested;
                        _loadingImage = null;
                        _disposeLoadingImage = false;
                        if (dispose) image.Dispose();
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (_disposed || !_images.Contains(image)) { image.Dispose(); return null; }
                currentIndex = _images.IndexOf(image);
            }
        }
        finally { _decodeGate.Release(); }
        // Awaiting the actual decode replaces the old IsDone polling loop.
        if (currentIndex >= 0) StartCaching(currentIndex, false);
        OnFinishLoadingImage?.Invoke(this, EventArgs.Empty);
        return image;
    }

    public void StartCaching(int index, bool includeCurrentIndex)
    {
        lock (_sync)
        {
            CancelPreloading();
            if (_disposed || At(index) is not IgPhoto current) return;
            var selected = new HashSet<IgPhoto> { current };
            var queue = new List<IgPhoto>();
            if (includeCurrentIndex && _maxQueue > 0) queue.Add(current);
            for (var distance = 1; distance <= Math.Min(_maxQueue, _images.Count - 1); distance++)
            {
                foreach (var i in new[] { (index + distance) % _images.Count, (index - distance + _images.Count) % _images.Count })
                    if (selected.Add(_images[i])) queue.Add(_images[i]);
            }
            foreach (var image in _images.Where(x => !selected.Contains(x))) DisposeOrDeferLocked(image);
            // With zero neighbours there is no task, metadata ping, timer, or hidden current-image job.
            if (queue.Count == 0) { _preloadTask = Task.CompletedTask; return; }
            var cancellation = new CancellationTokenSource();
            _preloadCancellation = cancellation;
            var options = ReadOptions;
            var singleFrameFormats = _singleFrameFormats.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _preloadTask = Task.Run(async () =>
            {
                try
                {
                    foreach (var image in queue)
                    {
                        await _decodeGate.WaitAsync(cancellation.Token).ConfigureAwait(false);
                        try
                        {
                            cancellation.Token.ThrowIfCancellationRequested();
                            lock (_sync)
                            {
                                if (_disposed || !_images.Contains(image) || image.IsDone) continue;
                                _loadingImage = image;
                                _disposeLoadingImage = false;
                            }
                            try
                            {
                                if (image != current && (MaxImageDimensionToCache > 0 || MaxFileSizeInMbToCache > 0))
                                {
                                    var metadata = image.Metadata;
                                    if (metadata == null)
                                    {
                                        metadata = PhotoCodec.LoadMetadata(image.FilePath);
                                        if (metadata != null) image.Metadata = metadata;
                                    }
                                    if (metadata != null
                                        && ((MaxImageDimensionToCache > 0 && Math.Max(metadata.RenderedWidth, metadata.RenderedHeight) > MaxImageDimensionToCache)
                                            || (MaxFileSizeInMbToCache > 0 && metadata.FileSize / 1048576f > MaxFileSizeInMbToCache))) continue;
                                }
                                await image.LoadAsync(options with
                                {
                                    FirstFrameOnly = singleFrameFormats.Contains(image.Extension),
                                }, cancellation).ConfigureAwait(false);
                            }
                            finally
                            {
                                lock (_sync)
                                {
                                    var dispose = _disposeLoadingImage || _disposed || !_images.Contains(image) || cancellation.IsCancellationRequested;
                                    _loadingImage = null;
                                    _disposeLoadingImage = false;
                                    if (dispose) image.Dispose();
                                }
                            }
                        }
                        // Neighbour failures do not prevent the foreground image from opening.
                        catch (Exception ex) when (ex is not OperationCanceledException) { }
                        finally { _decodeGate.Release(); }
                    }
                }
                catch (OperationCanceledException) { }
                finally
                {
                    lock (_sync)
                    {
                        if (_preloadCancellation == cancellation) _preloadCancellation = null;
                        cancellation.Dispose();
                    }
                }
            });
        }
    }

    /// <summary>Completes when the currently scheduled finite preload batch finishes.</summary>
    public Task WaitForPreloadingAsync() { lock (_sync) return _preloadTask; }
    public void CancelLoading(int index) { lock (_sync) At(index)?.CancelLoading(); }
    public IgMetadata? GetMetadata(int index, int? frameIndex)
    {
        IgPhoto? image;
        string filePath;
        CodecReadOptions options;
        lock (_sync)
        {
            image = At(index);
            if (image == null) return null;
            if (image.Metadata != null && image.Metadata.FrameIndex == frameIndex)
                return image.Metadata;
            filePath = image.FilePath;
            options = ReadOptions with { FrameIndex = frameIndex };
        }

        var metadata = PhotoCodec.LoadMetadata(filePath, options);
        lock (_sync)
        {
            if (!_disposed && _images.Contains(image))
                image.Metadata = metadata;
        }
        return metadata;
    }
    public void Add(string path, int index = -1) => Add([path], index);
    public void Add(IEnumerable<string> paths, int index = -1)
    {
        lock (_sync)
        {
            CancelPreloading();
            var items = paths.Select(x => new IgPhoto(x));
            if (index < 0) _images.AddRange(items); else _images.InsertRange(index, items);
        }
    }
    public bool IsCached(int index) { lock (_sync) return At(index)?.ImgData.IsImageNull == false; }
    public string GetFilePath(int index) { lock (_sync) return At(index)?.FilePath ?? string.Empty; }
    public string GetFileExtension(int index) => Path.GetExtension(GetFilePath(index));
    public void SetFileName(int index, string path) { lock (_sync) { CancelPreloading(); if (At(index) is IgPhoto image) image.FilePath = path; } }
    public int IndexOf(string path) { lock (_sync) return _images.FindIndex(x => string.Equals(x.FilePath, path, StringComparison.OrdinalIgnoreCase)); }
    public void Unload(int index) { lock (_sync) if (At(index) is IgPhoto image) DisposeOrDeferLocked(image); }
    public void Remove(int index)
    {
        lock (_sync)
        {
            CancelPreloading();
            if (At(index) is not IgPhoto image) return;
            DisposeOrDeferLocked(image);
            _images.RemoveAt(index);
            if (_current == image) _current = null;
        }
    }
    public void ClearCache() { lock (_sync) { CancelPreloading(); foreach (var image in _images) DisposeOrDeferLocked(image); } }
    public void Clear() { lock (_sync) { ClearCache(); _images.Clear(); _current = null; } }
    public void Reset() => Clear();
    public void UpdateCache()
    {
        lock (_sync)
        {
            ClearCache();
            // Reload the displayed image on demand; optional neighbours follow normal navigation.
        }
    }
    public bool ContainsDirPathOf(string path)
    {
        lock (_sync) return _images.Any(x => string.Equals(Path.GetDirectoryName(x.FilePath), Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase));
    }
    public void Dispose() { lock (_sync) { if (_disposed) return; _disposed = true; Clear(); } }
}
