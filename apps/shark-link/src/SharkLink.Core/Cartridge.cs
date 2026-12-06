namespace SharkLink;

/// <summary>
/// What the windows of Shark Link need from a cartridge connection: where it is (menu / game), memory
/// reads and writes in a game, and the memory card commands in the menu. <see cref="GameSharkClient"/> is
/// the Datel V3 cable (Pro 3.x), <see cref="GameShark2Client"/> the Comms Link of GameShark 2.0 - 2.4.
/// A command a cartridge does not have throws a <see cref="SharkException"/>.
/// </summary>
public abstract class Cartridge : IDisposable
{
    public abstract string PortName { get; }

    /// <summary>Where the cartridge was at the last <see cref="GetMode"/>.</summary>
    public CartMode Mode { get; protected set; }

    /// <summary>Type and version (Pro 3.x, main menu); null when the cartridge cannot tell.</summary>
    public virtual CartInfo? Info => null;

    /// <summary>A short name for the window title / status ("GameShark Pro 3.2", "GameShark 2.x").</summary>
    public abstract string Name { get; }

    /// <summary>Main menu or in a game. In a game the game continues afterwards.</summary>
    public abstract CartMode GetMode(CancellationToken ct = default);

    /// <summary>Reads memory (in a game). The game is stopped during the transfer and continues afterwards.</summary>
    public byte[] ReadMemory(uint address, int length, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
        return ReadMemory([(address, length)], progress, ct)[0];
    }

    /// <summary>Reads several ranges in one go; <paramref name="progress"/> counts bytes over all ranges.</summary>
    public abstract byte[][] ReadMemory(IReadOnlyList<(uint Address, int Length)> ranges, IProgress<int>? progress = null, CancellationToken ct = default);

    /// <summary>Writes memory (in a game).</summary>
    public abstract void WriteMemory(uint address, byte[] data, IProgress<int>? progress = null, CancellationToken ct = default);

    /// <summary>True when the cartridge has the name-based memory card commands below (Pro 3.2).</summary>
    public virtual bool HasCardFileCommands => false;

    /// <summary>Delete and Format exist (Pro 3.2); the 2.x card screen has neither.</summary>
    public virtual bool CanDeleteCardFiles => HasCardFileCommands;

    public virtual bool CanFormatCards => HasCardFileCommands;

    /// <summary>True when listing a card reads its saves whole (GameShark 2.x: about 3 s per block).</summary>
    public virtual bool CardListIsSlow => false;

    /// <summary>"Read Card": makes the cartridge look at the cards again. Nothing to do on a Pro 3.2.</summary>
    public virtual void RefreshCards(CancellationToken ct = default) { }

    /// <summary>The Mem Card window closes: a cartridge that opened a card screen goes back to its main menu.</summary>
    public virtual void EndCardSession(CancellationToken ct = default) { }

    public virtual List<CardSave>? ListCardFiles(int slot, CancellationToken ct = default) => throw CardsNotSupported();

    public virtual byte[] ReadCardFile(int slot, string name, int length, IProgress<int>? progress = null, CancellationToken ct = default) =>
        throw CardsNotSupported();

    public virtual int WriteCardFile(int slot, string name, byte[] data, IProgress<int>? progress = null, Action? writing = null,
        CancellationToken ct = default) => throw CardsNotSupported();

    public virtual void DeleteCardFile(int slot, string name, CancellationToken ct = default) => throw CardsNotSupported();

    public virtual void FormatCard(int slot, CancellationToken ct = default) => throw CardsNotSupported();

    public virtual bool CardFileExists(int slot, string name, CancellationToken ct = default) => throw CardsNotSupported();

    protected SharkException CardsNotSupported() => new($"{Name}: this memory card function is not available on this cartridge.");

    public abstract void Dispose();
}
