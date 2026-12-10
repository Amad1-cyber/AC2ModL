// Adapted from AC2RE (https://github.com/tfarley/AC2RE), MIT License, Copyright (c) 2022 tfarley.
using System.Diagnostics.CodeAnalysis;
using AC2RE.Definitions;

namespace MODAC2.Server;

/// <summary>Reassembles fragments and hands complete messages out in sequence order.</summary>
internal sealed class BlobQueue
{
    private readonly Dictionary<NetBlobId, NetBlob> _partial = new();
    private readonly PriorityQueue<NetBlob, ulong> _complete = new();
    private ulong _nextSeq;
    private readonly HashSet<ulong> _queued = new();
    private const int MaxBuffered = 256, MaxFragments = 256;

    public void Add(NetBlobFrag frag)
    {
        var sequence = frag.blobId.sequenceId;
        if (sequence < _nextSeq || _queued.Contains(sequence)) return;
        if (sequence - _nextSeq > 4096 || frag.fragCount is 0 or > MaxFragments ||
            frag.fragIndex >= frag.fragCount || frag.payload.Length > NetBlobFrag.MAX_SIZE)
            throw new InvalidDataException("Invalid or out-of-window message fragment.");
        if (frag.fragCount == 1)
        {
            Finish(new NetBlob(frag));
            return;
        }

        if (_partial.TryGetValue(frag.blobId, out var blob))
        {
            if (blob.fragCount != frag.fragCount || blob.queueId != frag.queueId)
                throw new InvalidDataException("Conflicting message fragments.");
            blob.addFragment(frag);
        }
        else
        {
            if (_partial.Count + _complete.Count >= MaxBuffered) throw new InvalidDataException("Too many pending messages.");
            _partial[frag.blobId] = blob = new NetBlob(frag);
        }

        if (blob.payload is not null)
        {
            Finish(blob);
            _partial.Remove(blob.blobId);
        }
    }

    private void Finish(NetBlob blob)
    {
        if (_complete.Count >= MaxBuffered) throw new InvalidDataException("Too many queued messages.");
        _queued.Add(blob.blobId.sequenceId);
        _complete.Enqueue(blob, blob.blobId.sequenceId);
    }

    /// <summary>
    /// Takes messages from the front of the line, in order, for as long as the next one is one <paramref name="wanted"/> says yes to (Networking
    /// grade 3: a player's position reports go on at once). The first message that is not wanted, or the first one still missing, stops it,
    /// so nothing is ever taken ahead of a message before it.
    /// </summary>
    public int DequeueWhile(Func<NetBlob, bool> wanted, Action<NetBlob> handle)
    {
        var taken = 0;
        while (_complete.TryPeek(out var next, out _))
        {
            if (next.blobId.sequenceId > _nextSeq) break;
            if (next.blobId.sequenceId < _nextSeq) { _complete.Dequeue(); _queued.Remove(next.blobId.sequenceId); continue; } // a duplicate
            if (!wanted(next)) break;
            _complete.Dequeue();
            _queued.Remove(next.blobId.sequenceId);
            _nextSeq++;
            handle(next);
            taken++;
        }
        return taken;
    }

    public bool TryDequeue([NotNullWhen(true)] out NetBlob? result)
    {
        while (_complete.TryPeek(out var next, out _))
        {
            if (next.blobId.sequenceId > _nextSeq) break;
            _complete.Dequeue();
            _queued.Remove(next.blobId.sequenceId);
            if (next.blobId.sequenceId < _nextSeq) continue; // duplicate
            _nextSeq++;
            result = next;
            return true;
        }
        result = null;
        return false;
    }
}
