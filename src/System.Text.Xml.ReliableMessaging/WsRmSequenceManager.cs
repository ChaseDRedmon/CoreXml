using System.Globalization;

namespace System.Text.Xml.ReliableMessaging;

/// <summary>Lifecycle state of a managed WS-RM sequence.</summary>
public enum WsRmSequenceState
{
    /// <summary>The sequence is active and accepting messages.</summary>
    Active = 0,

    /// <summary>The sequence has been closed and rejects new messages.</summary>
    Closed = 1,

    /// <summary>The sequence has been terminated.</summary>
    Terminated = 2,
}

/// <summary>Outcome of processing an inbound WS-RM message number.</summary>
public enum WsRmDeliveryStatus
{
    /// <summary>The message filled the next contiguous position and triggered in-order delivery.</summary>
    Delivered = 0,

    /// <summary>The message arrived out of order within the window and was buffered awaiting earlier gaps.</summary>
    Buffered = 1,

    /// <summary>The message number had already been received and was suppressed as a duplicate.</summary>
    Duplicate = 2,
}

/// <summary>Result returned by <see cref="WsRmSequenceManager.RecordInboundMessage"/>.</summary>
public sealed class WsRmDeliveryResult
{
    /// <summary>Initializes a new <see cref="WsRmDeliveryResult"/>.</summary>
    public WsRmDeliveryResult(
        WsRmDeliveryStatus status,
        IReadOnlyList<ulong> deliveredMessages,
        ulong highestContiguous,
        ulong highestReceived)
    {
        ArgumentNullException.ThrowIfNull(deliveredMessages);
        Status = status;
        DeliveredMessages = deliveredMessages;
        HighestContiguous = highestContiguous;
        HighestReceived = highestReceived;
    }

    /// <summary>Gets the delivery outcome.</summary>
    public WsRmDeliveryStatus Status { get; }

    /// <summary>Gets the contiguous sequence numbers released for in-order delivery (empty when buffered or duplicate).</summary>
    public IReadOnlyList<ulong> DeliveredMessages { get; }

    /// <summary>Gets the highest contiguous in-order message number delivered so far.</summary>
    public ulong HighestContiguous { get; }

    /// <summary>Gets the highest message number accepted so far (including buffered out-of-order messages).</summary>
    public ulong HighestReceived { get; }
}

/// <summary>Immutable point-in-time snapshot of a WS-RM sequence.</summary>
public sealed class WsRmSequenceSnapshot
{
    /// <summary>Initializes a new <see cref="WsRmSequenceSnapshot"/>.</summary>
    public WsRmSequenceSnapshot(
        string identifier,
        WsRmVersion version,
        WsRmSequenceState state,
        ulong highestContiguous,
        ulong highestReceived,
        ulong highestOutbound,
        ulong? lastMessageNumber,
        int bufferedCount,
        long duplicateCount,
        long deliveredCount,
        IReadOnlyList<WsRmMessageRange> acknowledgementRanges,
        IReadOnlyList<ulong> pendingNacks,
        IReadOnlyList<WsRmMessageRange> outboundAcknowledgedRanges)
    {
        Identifier = identifier;
        Version = version;
        State = state;
        HighestContiguous = highestContiguous;
        HighestReceived = highestReceived;
        HighestOutbound = highestOutbound;
        LastMessageNumber = lastMessageNumber;
        BufferedCount = bufferedCount;
        DuplicateCount = duplicateCount;
        DeliveredCount = deliveredCount;
        AcknowledgementRanges = acknowledgementRanges;
        PendingNacks = pendingNacks;
        OutboundAcknowledgedRanges = outboundAcknowledgedRanges;
    }

    /// <summary>Gets the sequence identifier.</summary>
    public string Identifier { get; }

    /// <summary>Gets the configured WS-RM version.</summary>
    public WsRmVersion Version { get; }

    /// <summary>Gets the lifecycle state.</summary>
    public WsRmSequenceState State { get; }

    /// <summary>Gets the highest contiguous inbound message number delivered.</summary>
    public ulong HighestContiguous { get; }

    /// <summary>Gets the highest inbound message number received.</summary>
    public ulong HighestReceived { get; }

    /// <summary>Gets the highest outbound message number issued.</summary>
    public ulong HighestOutbound { get; }

    /// <summary>Gets the last message number declared by close/terminate, if any.</summary>
    public ulong? LastMessageNumber { get; }

    /// <summary>Gets the number of out-of-order messages currently buffered.</summary>
    public int BufferedCount { get; }

    /// <summary>Gets the cumulative count of suppressed duplicates.</summary>
    public long DuplicateCount { get; }

    /// <summary>Gets the cumulative count of messages delivered in order.</summary>
    public long DeliveredCount { get; }

    /// <summary>Gets the coalesced inbound acknowledgement ranges.</summary>
    public IReadOnlyList<WsRmMessageRange> AcknowledgementRanges { get; }

    /// <summary>Gets the currently missing inbound sequence numbers (bounded by <see cref="WsRmLimits.MaxNacks"/>).</summary>
    public IReadOnlyList<ulong> PendingNacks { get; }

    /// <summary>Gets the coalesced outbound ranges acknowledged by the remote peer.</summary>
    public IReadOnlyList<WsRmMessageRange> OutboundAcknowledgedRanges { get; }
}

/// <summary>
/// Thread-safe, bounded WS-ReliableMessaging 1.1/1.2 sequence lifecycle manager supporting sequence creation,
/// outbound numbering, inbound duplicate suppression, out-of-order buffering with in-order delivery draining,
/// acknowledgements, gaps/Nacks, and close/terminate transitions with <see cref="ulong"/> overflow protection.
/// </summary>
public sealed class WsRmSequenceManager
{
    private readonly Lock _gate = new();
    private readonly WsRmLimits _limits;
    private readonly WsRmVersion _version;
    private readonly Dictionary<string, SequenceEntry> _sequences = new(StringComparer.Ordinal);

    private sealed class SequenceEntry
    {
        internal SequenceEntry(string identifier, TimeSpan? expires)
        {
            Identifier = identifier;
            Expires = expires;
        }

        internal string Identifier { get; }
        internal TimeSpan? Expires { get; }
        internal WsRmSequenceState State { get; set; } = WsRmSequenceState.Active;
        internal ulong HighestContiguous { get; set; }
        internal ulong HighestReceived { get; set; }
        internal ulong HighestOutbound { get; set; }
        internal ulong? LastMessageNumber { get; set; }
        internal long DuplicateCount { get; set; }
        internal long DeliveredCount { get; set; }
        internal SortedSet<ulong> PendingOutOfOrder { get; } = [];
        internal List<WsRmMessageRange> OutboundAcked { get; } = [];
    }

    /// <summary>Initializes a new <see cref="WsRmSequenceManager"/>.</summary>
    public WsRmSequenceManager(WsRmLimits? limits = null, WsRmVersion version = WsRmVersion.Version12)
    {
        _limits = (limits ?? WsRmLimits.Default).ValidateAndClone();
        _version = version;
    }

    /// <summary>Gets the WS-RM specification version configured for this manager.</summary>
    public WsRmVersion Version => _version;

    /// <summary>Gets the current count of tracked sequences (active and retained closed/terminated entries).</summary>
    public int SequenceCount
    {
        get
        {
            lock (_gate)
                return _sequences.Count;
        }
    }

    /// <summary>Gets the current count of active sequences.</summary>
    public int ActiveSequenceCount
    {
        get
        {
            lock (_gate)
            {
                int count = 0;
                foreach (SequenceEntry entry in _sequences.Values)
                {
                    if (entry.State == WsRmSequenceState.Active)
                        count++;
                }

                return count;
            }
        }
    }

    /// <summary>Creates a new active sequence and returns a <see cref="WsRmCreateSequenceResponse"/>.</summary>
    public WsRmCreateSequenceResponse CreateSequence(string? identifier = null, TimeSpan? expires = null)
    {
        string id = identifier ?? $"urn:uuid:{Guid.NewGuid():D}";
        ValidateIdentifier(id);

        lock (_gate)
        {
            AddSequenceEntryLocked(id, expires);
        }

        return new WsRmCreateSequenceResponse(id, expires);
    }

    /// <summary>Registers an inbound sequence identifier explicitly.</summary>
    public void RegisterInboundSequence(string identifier, TimeSpan? expires = null)
    {
        ValidateIdentifier(identifier);

        lock (_gate)
        {
            AddSequenceEntryLocked(identifier, expires);
        }
    }

    private void AddSequenceEntryLocked(string id, TimeSpan? expires)
    {
        if (!TryCheckActiveCapacity(out WsRmException? capacityError))
        {
            if (_sequences.ContainsKey(id))
                throw new WsRmException($"Sequence '{id}' already exists.", WsRmFailureKind.DuplicateSequence);
            throw capacityError!;
        }

        if (!_sequences.TryAdd(id, new SequenceEntry(id, expires)))
            throw new WsRmException($"Sequence '{id}' already exists.", WsRmFailureKind.DuplicateSequence);
    }

    /// <summary>Allocates the next outbound message number for <paramref name="identifier"/> using checked arithmetic.</summary>
    public ulong NextOutboundMessageNumber(string identifier)
    {
        ValidateIdentifier(identifier);

        lock (_gate)
        {
            SequenceEntry entry = GetRequiredEntry(identifier);
            EnsureAccepting(entry);

            if (entry.HighestOutbound >= _limits.MaxMessageNumber || entry.HighestOutbound >= ulong.MaxValue - 1)
            {
                throw new WsRmException(
                    string.Create(CultureInfo.InvariantCulture, $"Outbound message number exceeds MaxMessageNumber ({_limits.MaxMessageNumber})."),
                    WsRmFailureKind.MessageNumberOverflow);
            }

            ulong next = checked(entry.HighestOutbound + 1);
            entry.HighestOutbound = next;
            return next;
        }
    }

    /// <summary>
    /// Records an inbound message number, suppressing duplicates, enforcing window and overflow caps,
    /// and draining any contiguous out-of-order messages for in-order delivery.
    /// </summary>
    public WsRmDeliveryResult RecordInboundMessage(string identifier, ulong messageNumber)
    {
        ValidateIdentifier(identifier);
        if (messageNumber == 0 || messageNumber > _limits.MaxMessageNumber || messageNumber == ulong.MaxValue)
        {
            throw new WsRmException(
                string.Create(CultureInfo.InvariantCulture, $"Message number {messageNumber} is outside [1, {_limits.MaxMessageNumber}]."),
                WsRmFailureKind.MessageNumberOverflow);
        }

        lock (_gate)
        {
            SequenceEntry entry = GetRequiredEntry(identifier);
            EnsureAccepting(entry);

            if (entry.LastMessageNumber is { } last && messageNumber > last)
            {
                throw new WsRmException(
                    string.Create(CultureInfo.InvariantCulture, $"Message number {messageNumber} exceeds declared LastMsgNumber {last}."),
                    WsRmFailureKind.SequenceClosed);
            }

            if (messageNumber <= entry.HighestContiguous)
            {
                entry.DuplicateCount++;
                return new WsRmDeliveryResult(WsRmDeliveryStatus.Duplicate, [], entry.HighestContiguous, entry.HighestReceived);
            }

            ulong distance = messageNumber - entry.HighestContiguous;
            if (distance > (ulong)_limits.MaxWindowSize)
            {
                throw new WsRmException(
                    string.Create(CultureInfo.InvariantCulture, $"Message number {messageNumber} exceeds receive window size {_limits.MaxWindowSize}."),
                    WsRmFailureKind.WindowExceeded);
            }

            if (entry.PendingOutOfOrder.Contains(messageNumber))
            {
                entry.DuplicateCount++;
                return new WsRmDeliveryResult(WsRmDeliveryStatus.Duplicate, [], entry.HighestContiguous, entry.HighestReceived);
            }

            ulong nextExpected = checked(entry.HighestContiguous + 1);
            if (messageNumber == nextExpected)
            {
                var delivered = new List<ulong>(1) { messageNumber };
                entry.HighestContiguous = messageNumber;
                entry.DeliveredCount++;

                while (entry.PendingOutOfOrder.Count > 0)
                {
                    ulong candidate = checked(entry.HighestContiguous + 1);
                    if (!entry.PendingOutOfOrder.Remove(candidate))
                        break;

                    entry.HighestContiguous = candidate;
                    entry.DeliveredCount++;
                    delivered.Add(candidate);
                }

                if (entry.HighestContiguous > entry.HighestReceived)
                    entry.HighestReceived = entry.HighestContiguous;

                return new WsRmDeliveryResult(WsRmDeliveryStatus.Delivered, delivered.ToArray(), entry.HighestContiguous, entry.HighestReceived);
            }

            if (entry.PendingOutOfOrder.Count >= _limits.MaxWindowSize)
            {
                throw new WsRmException(
                    string.Create(CultureInfo.InvariantCulture, $"Out-of-order buffer reached MaxWindowSize ({_limits.MaxWindowSize})."),
                    WsRmFailureKind.WindowExceeded);
            }

            entry.PendingOutOfOrder.Add(messageNumber);
            if (messageNumber > entry.HighestReceived)
                entry.HighestReceived = messageNumber;

            return new WsRmDeliveryResult(WsRmDeliveryStatus.Buffered, [], entry.HighestContiguous, entry.HighestReceived);
        }
    }

    /// <summary>Builds a coalesced WS-RM <see cref="WsRmSequenceAcknowledgement"/> snapshot for inbound state.</summary>
    public WsRmSequenceAcknowledgement BuildAcknowledgement(string identifier, bool includeNacks = true, bool final = false)
    {
        ValidateIdentifier(identifier);

        lock (_gate)
        {
            SequenceEntry entry = GetRequiredEntry(identifier);
            return BuildAcknowledgementCore(entry, includeNacks, final || entry.State != WsRmSequenceState.Active);
        }
    }

    /// <summary>Applies an inbound peer <see cref="WsRmSequenceAcknowledgement"/> to outbound tracking state.</summary>
    public void ApplyAcknowledgement(string identifier, WsRmSequenceAcknowledgement acknowledgement)
    {
        ValidateIdentifier(identifier);
        ArgumentNullException.ThrowIfNull(acknowledgement);

        if (!string.Equals(identifier, acknowledgement.Identifier, StringComparison.Ordinal))
            throw new WsRmException("Acknowledgement identifier does not match target sequence.", WsRmFailureKind.InvalidMessage);

        ValidateRanges(acknowledgement.AcknowledgementRanges, _limits);

        lock (_gate)
        {
            SequenceEntry entry = GetRequiredEntry(identifier);
            if (entry.State == WsRmSequenceState.Terminated)
                throw new WsRmException($"Sequence '{identifier}' is terminated.", WsRmFailureKind.SequenceTerminated);

            var candidate = new List<WsRmMessageRange>(entry.OutboundAcked);
            for (int i = 0; i < acknowledgement.AcknowledgementRanges.Count; i++)
                MergeRange(candidate, acknowledgement.AcknowledgementRanges[i], _limits.MaxAcknowledgementRanges);

            entry.OutboundAcked.Clear();
            entry.OutboundAcked.AddRange(candidate);
        }
    }

    /// <summary>Determines whether the specified outbound message number has been acknowledged.</summary>
    public bool IsOutboundAcknowledged(string identifier, ulong messageNumber)
    {
        ValidateIdentifier(identifier);

        lock (_gate)
        {
            SequenceEntry entry = GetRequiredEntry(identifier);
            for (int i = 0; i < entry.OutboundAcked.Count; i++)
            {
                WsRmMessageRange r = entry.OutboundAcked[i];
                if (messageNumber < r.Lower)
                    return false;
                if (messageNumber <= r.Upper)
                    return true;
            }

            return false;
        }
    }

    /// <summary>Transitions the sequence to <see cref="WsRmSequenceState.Closed"/> and returns a final acknowledgement.</summary>
    public WsRmSequenceAcknowledgement CloseSequence(string identifier, ulong? lastMessageNumber = null)
    {
        ValidateIdentifier(identifier);
        if (lastMessageNumber is { } last && (last == 0 || last > _limits.MaxMessageNumber || last == ulong.MaxValue))
            throw new WsRmException("LastMessageNumber is outside valid range.", WsRmFailureKind.MessageNumberOverflow);

        lock (_gate)
        {
            SequenceEntry entry = GetRequiredEntry(identifier);
            if (entry.State == WsRmSequenceState.Terminated)
                throw new WsRmException($"Sequence '{identifier}' is already terminated.", WsRmFailureKind.SequenceTerminated);

            if (lastMessageNumber is not null)
                entry.LastMessageNumber = lastMessageNumber;
            entry.State = WsRmSequenceState.Closed;
            return BuildAcknowledgementCore(entry, includeNacks: true, final: true);
        }
    }

    /// <summary>Transitions the sequence to <see cref="WsRmSequenceState.Terminated"/>, releases out-of-order buffers, and returns a final acknowledgement.</summary>
    public WsRmSequenceAcknowledgement TerminateSequence(string identifier, ulong? lastMessageNumber = null)
    {
        ValidateIdentifier(identifier);
        if (lastMessageNumber is { } last && (last == 0 || last > _limits.MaxMessageNumber || last == ulong.MaxValue))
            throw new WsRmException("LastMessageNumber is outside valid range.", WsRmFailureKind.MessageNumberOverflow);

        lock (_gate)
        {
            SequenceEntry entry = GetRequiredEntry(identifier);
            if (entry.State == WsRmSequenceState.Terminated)
                throw new WsRmException($"Sequence '{identifier}' is already terminated.", WsRmFailureKind.SequenceTerminated);

            if (lastMessageNumber is not null)
                entry.LastMessageNumber = lastMessageNumber;

            WsRmSequenceAcknowledgement finalAck = BuildAcknowledgementCore(entry, includeNacks: true, final: true);
            entry.State = WsRmSequenceState.Terminated;
            entry.PendingOutOfOrder.Clear();
            return finalAck;
        }
    }

    /// <summary>Removes a sequence record from tracking.</summary>
    public bool RemoveSequence(string identifier)
    {
        ValidateIdentifier(identifier);
        lock (_gate)
            return _sequences.Remove(identifier);
    }

    /// <summary>Returns an immutable snapshot of the current state of <paramref name="identifier"/>.</summary>
    public WsRmSequenceSnapshot GetSnapshot(string identifier)
    {
        ValidateIdentifier(identifier);
        lock (_gate)
        {
            SequenceEntry entry = GetRequiredEntry(identifier);
            WsRmSequenceAcknowledgement ack = BuildAcknowledgementCore(entry, includeNacks: true, final: entry.State != WsRmSequenceState.Active);
            return new WsRmSequenceSnapshot(
                entry.Identifier,
                _version,
                entry.State,
                entry.HighestContiguous,
                entry.HighestReceived,
                entry.HighestOutbound,
                entry.LastMessageNumber,
                entry.PendingOutOfOrder.Count,
                entry.DuplicateCount,
                entry.DeliveredCount,
                ack.AcknowledgementRanges,
                ack.Nacks,
                entry.OutboundAcked.ToArray());
        }
    }

    private WsRmSequenceAcknowledgement BuildAcknowledgementCore(SequenceEntry entry, bool includeNacks, bool final)
    {
        if (entry.HighestContiguous == 0 && entry.PendingOutOfOrder.Count == 0)
            return new WsRmSequenceAcknowledgement(entry.Identifier, [], [], final, None: true);

        var ranges = new List<WsRmMessageRange>();
        if (entry.HighestContiguous > 0)
            ranges.Add(new WsRmMessageRange(1, entry.HighestContiguous));

        ulong? runStart = null;
        ulong runEnd = 0;
        foreach (ulong num in entry.PendingOutOfOrder)
        {
            if (runStart is null)
            {
                runStart = num;
                runEnd = num;
            }
            else if (num == runEnd + 1)
            {
                runEnd = num;
            }
            else
            {
                AppendRangeBounded(ranges, new WsRmMessageRange(runStart.Value, runEnd), _limits.MaxAcknowledgementRanges);
                runStart = num;
                runEnd = num;
            }
        }

        if (runStart is not null)
            AppendRangeBounded(ranges, new WsRmMessageRange(runStart.Value, runEnd), _limits.MaxAcknowledgementRanges);

        IReadOnlyList<ulong> nacks = [];
        if (includeNacks && entry.PendingOutOfOrder.Count > 0)
        {
            var nackList = new List<ulong>();
            ulong cursor = checked(entry.HighestContiguous + 1);
            foreach (ulong present in entry.PendingOutOfOrder)
            {
                while (cursor < present && nackList.Count < _limits.MaxNacks)
                {
                    nackList.Add(cursor);
                    cursor++;
                }

                if (cursor == present)
                    cursor++;

                if (nackList.Count >= _limits.MaxNacks)
                    break;
            }

            if (nackList.Count > 0)
                nacks = nackList.ToArray();
        }

        return new WsRmSequenceAcknowledgement(entry.Identifier, ranges.ToArray(), nacks, final, None: false);
    }

    private static void AppendRangeBounded(List<WsRmMessageRange> ranges, WsRmMessageRange next, int maxRanges)
    {
        if (ranges.Count > 0 && next.Lower == ranges[^1].Upper + 1)
        {
            ranges[^1] = new WsRmMessageRange(ranges[^1].Lower, next.Upper);
            return;
        }

        if (ranges.Count >= maxRanges)
            throw new WsRmException(string.Create(CultureInfo.InvariantCulture, $"Acknowledgement ranges exceed MaxAcknowledgementRanges ({maxRanges})."), WsRmFailureKind.LimitExceeded);

        ranges.Add(next);
    }

    internal static void ValidateRanges(IReadOnlyList<WsRmMessageRange> ranges, WsRmLimits limits)
    {
        if (ranges.Count > limits.MaxAcknowledgementRanges)
            throw new WsRmException(string.Create(CultureInfo.InvariantCulture, $"Acknowledgement range count exceeds MaxAcknowledgementRanges ({limits.MaxAcknowledgementRanges})."), WsRmFailureKind.LimitExceeded);

        ulong prevUpper = 0;
        for (int i = 0; i < ranges.Count; i++)
        {
            WsRmMessageRange r = ranges[i];
            if (r.Lower == 0 || r.Upper < r.Lower || r.Upper > limits.MaxMessageNumber)
                throw new WsRmException("AcknowledgementRange is out of bounds.", WsRmFailureKind.InvalidRange);
            if (i > 0 && r.Lower <= prevUpper)
                throw new WsRmException("AcknowledgementRanges must be strictly ascending and non-overlapping.", WsRmFailureKind.InvalidRange);
            prevUpper = r.Upper;
        }
    }

    private static void MergeRange(List<WsRmMessageRange> list, WsRmMessageRange incoming, int maxRanges)
    {
        ulong newLower = incoming.Lower;
        ulong newUpper = incoming.Upper;
        int insertAt = 0;

        while (insertAt < list.Count && list[insertAt].Upper + 1 < newLower)
            insertAt++;

        int mergeEnd = insertAt;
        while (mergeEnd < list.Count && list[mergeEnd].Lower <= newUpper + 1)
        {
            if (list[mergeEnd].Lower < newLower)
                newLower = list[mergeEnd].Lower;
            if (list[mergeEnd].Upper > newUpper)
                newUpper = list[mergeEnd].Upper;
            mergeEnd++;
        }

        if (mergeEnd > insertAt)
        {
            list[insertAt] = new WsRmMessageRange(newLower, newUpper);
            if (mergeEnd - insertAt > 1)
                list.RemoveRange(insertAt + 1, mergeEnd - insertAt - 1);
            return;
        }

        if (list.Count >= maxRanges)
            throw new WsRmException(string.Create(CultureInfo.InvariantCulture, $"Outbound acknowledgement range count exceeds MaxAcknowledgementRanges ({maxRanges})."), WsRmFailureKind.LimitExceeded);

        list.Insert(insertAt, new WsRmMessageRange(newLower, newUpper));
    }

    private bool TryCheckActiveCapacity(out WsRmException? error)
    {
        long maxRetained = Math.Min((long)_limits.MaxActiveSequences * 4L, 1_000_000L);
        if (_sequences.Count >= maxRetained)
        {
            error = new WsRmException(
                string.Create(CultureInfo.InvariantCulture, $"Retained sequence count reached cap ({maxRetained}); call RemoveSequence to release terminated entries."),
                WsRmFailureKind.LimitExceeded);
            return false;
        }

        int active = 0;
        foreach (SequenceEntry e in _sequences.Values)
        {
            if (e.State == WsRmSequenceState.Active)
                active++;
        }

        if (active >= _limits.MaxActiveSequences)
        {
            error = new WsRmException(
                string.Create(CultureInfo.InvariantCulture, $"Active sequence count reached MaxActiveSequences ({_limits.MaxActiveSequences})."),
                WsRmFailureKind.LimitExceeded);
            return false;
        }

        error = null;
        return true;
    }

    private SequenceEntry GetRequiredEntry(string identifier)
    {
        if (!_sequences.TryGetValue(identifier, out SequenceEntry? entry))
            throw new WsRmException($"Unknown sequence identifier '{identifier}'.", WsRmFailureKind.SequenceNotFound);
        return entry;
    }

    private static void EnsureAccepting(SequenceEntry entry)
    {
        if (entry.State == WsRmSequenceState.Closed)
            throw new WsRmException($"Sequence '{entry.Identifier}' is closed.", WsRmFailureKind.SequenceClosed);
        if (entry.State == WsRmSequenceState.Terminated)
            throw new WsRmException($"Sequence '{entry.Identifier}' is terminated.", WsRmFailureKind.SequenceTerminated);
    }

    private void ValidateIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            throw new WsRmException("Sequence identifier must not be empty.", WsRmFailureKind.InvalidMessage);
        if (identifier.Length > _limits.MaxIdentifierLength)
            throw new WsRmException(string.Create(CultureInfo.InvariantCulture, $"Sequence identifier exceeds MaxIdentifierLength ({_limits.MaxIdentifierLength})."), WsRmFailureKind.LimitExceeded);
    }
}
