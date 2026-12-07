using MonoTorrent;
using MonoTorrent.PiecePicking;

namespace MyTorrent.Services;

/// <summary>
/// Streaming piece requester that concentrates initial swarm bandwidth onto the exact
/// first playback piece (plus optional MP4 tail atom) with duplicate-race protection,
/// then slides a compact lookahead window as playback advances.
/// </summary>
public sealed class FastStreamingPieceRequester : IStreamingPieceRequester
{
    private const int FastAheadPieces = 4;
    private const int WarmAheadPieces = 16;

    private readonly object _sync = new();
    private readonly PriorityPicker _picker = new(new StandardPicker());

    // Blocks received so far for pieces that are not yet complete/verified (pieceIndex -> blockIndexes).
    // Only used for UI feedback (stream buffer "in-progress" segment); never affects piece picking.
    private readonly Dictionary<int, HashSet<int>> _partialBlocks = new();

    private IPieceRequesterData? _data;
    private IMessageEnqueuer? _enqueuer;
    private ReadOnlyBitField[] _ignorables = Array.Empty<ReadOnlyBitField>();
    private BitField? _tempAvailable;
    private PieceSegment[] _pickBuffer = new PieceSegment[64];

    private int _fileStartPiece;
    private int _fileEndPiece = -1;
    private int _cursorPiece;
    private int _tailProbePiece = -1;
    private bool _tailSeekActive;
    private bool _hasConfiguredTarget;

    public bool InEndgameMode { get; private set; }

    public int CursorPiece
    {
        get { lock (_sync) return _cursorPiece; }
    }

    public int TailProbePiece
    {
        get { lock (_sync) return _tailProbePiece; }
    }

    public void Initialise(IPieceRequesterData torrentData, IMessageEnqueuer enqueuer, ReadOnlySpan<ReadOnlyBitField> ignorableBitfields)
    {
        lock (_sync)
        {
            _data = torrentData;
            _enqueuer = enqueuer;
            _partialBlocks.Clear();
            _ignorables = ignorableBitfields.ToArray();
            _tempAvailable = new BitField(torrentData.PieceCount);
            _picker.Initialise(torrentData);

            var maxPiece = Math.Max(0, torrentData.PieceCount - 1);
            if (_hasConfiguredTarget)
            {
                // Preserve target file boundaries configured before StartAsync() re-initialises the picker!
                _fileStartPiece = Math.Clamp(_fileStartPiece, 0, maxPiece);
                _fileEndPiece = Math.Clamp(_fileEndPiece, _fileStartPiece, maxPiece);
                _cursorPiece = Math.Clamp(_cursorPiece, _fileStartPiece, _fileEndPiece);
                if (_tailProbePiece >= 0)
                    _tailProbePiece = Math.Clamp(_tailProbePiece, _fileStartPiece, _fileEndPiece);
            }
            else
            {
                _fileStartPiece = 0;
                _fileEndPiece = maxPiece;
                _cursorPiece = 0;
                _tailProbePiece = -1;
            }
        }
    }

    public void ConfigureTarget(ITorrentManagerFile file, bool enableTailProbe)
    {
        lock (_sync)
        {
            _fileStartPiece = Math.Max(0, file.StartPieceIndex);
            _fileEndPiece = Math.Max(_fileStartPiece, file.EndPieceIndex);
            _cursorPiece = _fileStartPiece;
            _tailProbePiece = enableTailProbe && _fileEndPiece > _fileStartPiece
                ? _fileEndPiece
                : -1;
            _tailSeekActive = false;
            _hasConfiguredTarget = true;
        }
    }

    public void SetTailProbe(ITorrentManagerFile file, long bytePosition)
    {
        lock (_sync)
        {
            if (_data == null) return;
            var piece = ByteToFilePiece(file, bytePosition);
            _tailProbePiece = piece;
            _tailSeekActive = true;
        }
    }

    public void SeekToPosition(ITorrentManagerFile file, long position)
    {
        lock (_sync)
        {
            if (_data == null) return;
            _fileStartPiece = Math.Max(0, file.StartPieceIndex);
            _fileEndPiece = Math.Max(_fileStartPiece, file.EndPieceIndex);
            _cursorPiece = ByteToFilePiece(file, position);
        }
    }

    public void ReadToPosition(ITorrentManagerFile file, long position)
    {
        lock (_sync)
        {
            if (_data == null) return;
            _fileStartPiece = Math.Max(0, file.StartPieceIndex);
            _fileEndPiece = Math.Max(_fileStartPiece, file.EndPieceIndex);
            var piece = ByteToFilePiece(file, position);
            if (piece >= _cursorPiece || _cursorPiece - piece <= 2)
                _cursorPiece = piece;
        }
    }

    private int ByteToFilePiece(ITorrentManagerFile file, long fileOffset)
    {
        var pieceLength = Math.Max(1, _data!.PieceLength);
        var clamped = Math.Clamp(fileOffset, 0, Math.Max(0, file.Length - 1));
        var piece = (int)((file.OffsetInTorrent + clamped) / pieceLength);
        return Math.Clamp(piece, file.StartPieceIndex, file.EndPieceIndex);
    }

    public void AddRequests(ReadOnlySpan<(IRequester Peer, ReadOnlyBitField Available)> peers)
    {
        if (peers.Length == 0) return;

        var ordered = peers.ToArray();
        Array.Sort(ordered, (a, b) => b.Peer.DownloadSpeed.CompareTo(a.Peer.DownloadSpeed));

        var peerBitfields = new ReadOnlyBitField[ordered.Length];
        for (var i = 0; i < ordered.Length; i++)
            peerBitfields[i] = ordered[i].Available;

        for (var i = 0; i < ordered.Length; i++)
        {
            var entry = ordered[i];
            if (!entry.Peer.CanRequestMorePieces || (entry.Peer.IsChoking && (!entry.Peer.SupportsFastPeer || entry.Peer.IsAllowedFastPieces.Count == 0)))
                continue;

            AddRequests(entry.Peer, entry.Available, peerBitfields);
        }
    }

    public void AddRequests(IRequester peer, ReadOnlyBitField available, ReadOnlySpan<ReadOnlyBitField> otherPeers)
    {
        lock (_sync)
        {
            if (_data == null || _enqueuer == null || !peer.CanRequestMorePieces)
                return;

            var filtered = ApplyIgnorables(available);
            if (filtered.AllFalse)
                return;

            if (peer.IsChoking)
            {
                if (peer.SupportsFastPeer && peer.IsAllowedFastPieces.Count > 0)
                {
                    var fastPicked = PickFromRanges(peer, filtered, otherPeers, desiredCount: 1);
                    if (fastPicked == 0 && _picker.ContinueExistingRequest(peer, _fileStartPiece, _fileEndPiece, out var existing))
                        _enqueuer.EnqueueRequest(peer, existing);
                }
                return;
            }

            while (peer.CanRequestMorePieces &&
                   _picker.ContinueExistingRequest(peer, _cursorPiece, _fileEndPiece, out var cont))
            {
                _enqueuer.EnqueueRequest(peer, cont);
            }
            if (!peer.CanRequestMorePieces) return;

            var desired = Math.Clamp(peer.PreferredRequestAmount(_data.PieceLength), 2, 32);
            PickFromRanges(peer, filtered, otherPeers, desired);

            if (peer.CanRequestMorePieces && (InEndgameMode || filtered.TrueCount <= 4))
            {
                if (_picker.ContinueAnyExistingRequest(peer, filtered, 0, _data.PieceCount - 1, maxDuplicateRequests: 2, out var endSeg))
                {
                    InEndgameMode = true;
                    _enqueuer.EnqueueRequest(peer, endSeg);
                }
            }
        }
    }

    private int PickFromRanges(IRequester peer, ReadOnlyBitField filtered, ReadOnlySpan<ReadOnlyBitField> otherPeers, int desiredCount)
    {
        if (_pickBuffer.Length < desiredCount)
            _pickBuffer = new PieceSegment[desiredCount];

        var totalPicked = 0;

        // Find the first piece at or after _cursorPiece within the target file that this peer
        // actually has and we still need. This guarantees strictly sequential buffering right
        // from the playback head instead of falling back to random rarest-first pieces.
        var focusPiece = _cursorPiece;
        if (focusPiece < _fileStartPiece || focusPiece > _fileEndPiece)
            focusPiece = _fileStartPiece;

        if (!filtered[focusPiece])
        {
            var scanEnd = Math.Min(_fileEndPiece, focusPiece + WarmAheadPieces);
            for (var p = focusPiece + 1; p <= scanEnd; p++)
            {
                if (filtered[p])
                {
                    focusPiece = p;
                    break;
                }
            }
        }

        if (_tailSeekActive && _tailProbePiece >= _fileStartPiece && _tailProbePiece <= _fileEndPiece && filtered[_tailProbePiece])
        {
            // An HTTP tail seek (e.g. MKV SeekHead->Tags or MP4 moov) is actively blocked waiting
            // on _tailProbePiece: service it before focusPiece so metadata opening cannot stall.
            totalPicked += PickRange(peer, filtered, otherPeers, _tailProbePiece, _tailProbePiece, _pickBuffer.AsSpan(0, desiredCount), ref desiredCount);
            if (desiredCount > 0 && peer.CanRequestMorePieces && filtered[_tailProbePiece])
            {
                totalPicked += EnqueueDuplicateRequests(peer, filtered, _tailProbePiece, maxDuplicates: 3, maxCount: Math.Min(3, desiredCount), ref desiredCount);
            }
            if (desiredCount <= 0 || !peer.CanRequestMorePieces) return totalPicked;
        }

        totalPicked += PickRange(peer, filtered, otherPeers, focusPiece, focusPiece, _pickBuffer.AsSpan(0, desiredCount), ref desiredCount);
        if (desiredCount > 0 && peer.CanRequestMorePieces && filtered[focusPiece])
        {
            var dupCap = focusPiece == _cursorPiece ? Math.Min(6, desiredCount) : 3;
            totalPicked += EnqueueDuplicateRequests(peer, filtered, focusPiece, maxDuplicates: 3, maxCount: dupCap, ref desiredCount);
        }
        if (desiredCount <= 0 || !peer.CanRequestMorePieces) return totalPicked;

        if (!_tailSeekActive && _tailProbePiece >= _fileStartPiece && _tailProbePiece <= _fileEndPiece && filtered[_tailProbePiece])
        {
            var tailStart = Math.Max(_fileStartPiece, _tailProbePiece - 1);
            totalPicked += PickRange(peer, filtered, otherPeers, tailStart, _tailProbePiece, _pickBuffer.AsSpan(0, desiredCount), ref desiredCount);
            if (desiredCount > 0 && peer.CanRequestMorePieces && filtered[_tailProbePiece])
            {
                totalPicked += EnqueueDuplicateRequests(peer, filtered, _tailProbePiece, maxDuplicates: 2, maxCount: 1, ref desiredCount);
            }
            if (desiredCount <= 0 || !peer.CanRequestMorePieces) return totalPicked;
        }

        if (focusPiece < _fileEndPiece)
        {
            var fastStart = Math.Min(_fileEndPiece, focusPiece + 1);
            var fastEnd = Math.Min(_fileEndPiece, focusPiece + FastAheadPieces);
            totalPicked += PickRange(peer, filtered, otherPeers, fastStart, fastEnd, _pickBuffer.AsSpan(0, desiredCount), ref desiredCount);
            if (desiredCount <= 0 || !peer.CanRequestMorePieces) return totalPicked;
        }

        if (focusPiece + FastAheadPieces < _fileEndPiece)
        {
            var warmStart = Math.Min(_fileEndPiece, focusPiece + FastAheadPieces + 1);
            var warmEnd = Math.Min(_fileEndPiece, focusPiece + WarmAheadPieces);
            totalPicked += PickRange(peer, filtered, otherPeers, warmStart, warmEnd, _pickBuffer.AsSpan(0, desiredCount), ref desiredCount);
            if (desiredCount <= 0 || !peer.CanRequestMorePieces) return totalPicked;
        }

        if (!filtered[focusPiece])
        {
            totalPicked += PickRange(peer, filtered, otherPeers, _fileStartPiece, _fileEndPiece, _pickBuffer.AsSpan(0, desiredCount), ref desiredCount);
            if (desiredCount > 0 && peer.CanRequestMorePieces && _data != null)
            {
                totalPicked += PickRange(peer, filtered, otherPeers, 0, _data.PieceCount - 1, _pickBuffer.AsSpan(0, desiredCount), ref desiredCount);
            }
        }

        return totalPicked;
    }

    private int EnqueueDuplicateRequests(IRequester peer, ReadOnlyBitField filtered, int pieceIndex, int maxDuplicates, int maxCount, ref int remaining)
    {
        var count = 0;
        var cap = Math.Min(maxCount, remaining);
        while (count < cap &&
               peer.CanRequestMorePieces &&
               _picker.ContinueAnyExistingRequest(peer, filtered, pieceIndex, pieceIndex, maxDuplicateRequests: maxDuplicates, out var dupSeg))
        {
            _enqueuer!.EnqueueRequest(peer, dupSeg);
            count++;
            remaining--;
        }
        return count;
    }

    private int PickRange(
        IRequester peer,
        ReadOnlyBitField filtered,
        ReadOnlySpan<ReadOnlyBitField> otherPeers,
        int startIndex,
        int endIndex,
        Span<PieceSegment> buffer,
        ref int remaining)
    {
        if (remaining <= 0 || endIndex < startIndex || buffer.Length == 0)
            return 0;

        var picked = _picker.PickPiece(peer, filtered, otherPeers, startIndex, endIndex, buffer);
        if (picked > 0)
        {
            _enqueuer!.EnqueueRequests(peer, buffer[..picked]);
            remaining -= picked;
        }
        return picked;
    }

    private ReadOnlyBitField ApplyIgnorables(ReadOnlyBitField available)
    {
        var temp = _tempAvailable!;
        temp.From(available);
        foreach (var ig in _ignorables)
            temp.NAnd(ig);
        return temp;
    }

    public bool ValidatePiece(IRequester peer, PieceSegment pieceSegment, out bool pieceComplete, HashSet<IRequester> peersInvolved)
    {
        lock (_sync)
        {
            var valid = _picker.ValidatePiece(peer, pieceSegment, out pieceComplete, peersInvolved);
            if (valid)
            {
                if (pieceComplete)
                {
                    _partialBlocks.Remove(pieceSegment.PieceIndex);
                    if (pieceSegment.PieceIndex == _tailProbePiece)
                        _tailSeekActive = false;
                }
                else
                {
                    if (!_partialBlocks.TryGetValue(pieceSegment.PieceIndex, out var blocks))
                        _partialBlocks[pieceSegment.PieceIndex] = blocks = new HashSet<int>();
                    blocks.Add(pieceSegment.BlockIndex);
                }
            }
            return valid;
        }
    }

    /// <summary>
    /// Bytes already received (but not yet hash-verified) for a piece that is still downloading.
    /// Returns 0 once the piece is complete or if no block has arrived yet.
    /// </summary>
    public long GetPartialPieceBytes(int pieceIndex)
    {
        lock (_sync)
        {
            if (!_partialBlocks.TryGetValue(pieceIndex, out var blocks)) return 0;
            var pieceLength = _data?.PieceLength ?? 0;
            var bytes = (long)blocks.Count * Constants.BlockSize;
            return pieceLength > 0 ? Math.Min(bytes, pieceLength) : bytes;
        }
    }

    public bool IsInteresting(IRequester peer, ReadOnlyBitField bitField)
    {
        lock (_sync)
        {
            if (_data == null) return false;
            return _picker.IsInteresting(peer, ApplyIgnorables(bitField));
        }
    }

    public void CancelRequests(IRequester peer, int startPieceIndex, int endPieceIndex)
    {
        lock (_sync)
        {
            if (_data == null || _enqueuer == null) return;
            var buf = new PieceSegment[Math.Max(16, _picker.CurrentRequestCount())];
            var count = _picker.CancelRequests(peer, startPieceIndex, endPieceIndex, buf);
            if (count > 0)
                _enqueuer.EnqueueCancellations(peer, buf.AsSpan(0, count));
        }
    }

    public void RequestRejected(IRequester peer, PieceSegment pieceRequest)
    {
        lock (_sync)
        {
            _picker.RequestRejected(peer, pieceRequest);
        }
    }

    public int CurrentRequestCount()
    {
        lock (_sync)
        {
            return _picker.CurrentRequestCount();
        }
    }
}
