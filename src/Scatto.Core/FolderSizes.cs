using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Scatto.Core;

/// <summary>Il peso in byte di ogni sottocartella, per nome. Quelle di cui non si sa nulla mancano.</summary>
public delegate Task<IReadOnlyDictionary<string, long>> WeighFolders(string folder, CancellationToken ct);

/// <summary>Somma i file elencati da Everything. La sua opzione "dimensione cartelle" conterebbe anche quelli solo online.</summary>
static class FolderSizes
{
    internal const int Fields = 0x2 | 0x10 | 0x100; // cartella, dimensione, attributi
    internal const int Block = 100_000; // Everything serve una richiesta alla volta: una ricerca aspetta al massimo un blocco

    /// <param name="ask">Testo, primo elemento, quanti: la risposta di Everything, o null se non risponde.</param>
    internal static async Task<IReadOnlyDictionary<string, long>> ReadAsync(string folder, Func<string, int, int, Task<byte[]?>> ask)
    {
        var prefix = Path.TrimEndingDirectorySeparator(folder).TrimEnd('\\') + '\\';
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        for (int start = 0, count = Block; count == Block; start += count)
        {
            if (await ask($"\"{prefix}\" file:", start, Block).ConfigureAwait(false) is not { } reply) return new Dictionary<string, long>(); // un peso parziale sembrerebbe vero
            count = Add(reply, prefix, sizes);
        }
        return sizes;
    }

    static int Add(ReadOnlySpan<byte> reply, string prefix, Dictionary<string, long> sizes)
    {
        const int offline = 0x1000; // solo online: ha una dimensione, ma non occupa il disco
        var byName = sizes.GetAlternateLookup<ReadOnlySpan<char>>();
        try
        {
            var count = Int(reply, 4);
            for (var i = 0; i < count; i++)
            {
                var item = reply[Int(reply, 24 + i * 8)..];
                var length = Int(item, 0) * 2;
                var parent = MemoryMarshal.Cast<byte, char>(item.Slice(4, length));
                var rest = item[(4 + length + 2)..];
                var (size, attributes) = (BinaryPrimitives.ReadInt64LittleEndian(rest), Int(rest, 8));
                if (!parent.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue; // file sciolti, o un percorso simile
                var name = parent[prefix.Length..];
                if (name.IndexOf('\\') is >= 0 and var end) name = name[..end];

                ref var total = ref CollectionsMarshal.GetValueRefOrAddDefault(byName, name, out var known);
                if ((attributes & offline) == 0) total = Math.Max(total, 0) + Math.Max(size, 0);
                else if (!known) total = Entry.OnlyOnline;
            }
            return count;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("Risposta di Everything incompleta", e);
        }

        static int Int(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes[offset..]);
    }
}
