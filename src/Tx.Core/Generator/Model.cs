namespace Tx.Core.Generator;

internal sealed class ProductInfo
{
    public int Id;
    public string Sku = "";
    public string TypicalVendor = "";
    public decimal ListCost;
    public decimal ListPrice;
    public double Popularity = 1;
    public bool Dirty;
}

internal sealed class StaffInfo
{
    public int Id;
    public string Name = "";
    public string Job = "";
    public List<short> Locations = new();
}

internal sealed class CustomerInfo
{
    public int Id;
    public string Habit = "On time";
    public int TermsDays;
}

internal sealed class VendorInfo
{
    public int Id;
    public string Name = "";
    public string Habit = "Pay early";
    public int TermsDays;
}

internal sealed class StockCell
{
    public int OnHand;
    public int Reserved;

    /// <summary>Cost of the units on hand.</summary>
    public decimal Value;

    /// <summary>FIFO and LIFO: receipt lines with units left, oldest first. Empty under moving average.</summary>
    public readonly List<CostLayer> Layers = new();

    public bool Dirty;

    public int Available => OnHand - Reserved;
}

/// <summary>FIFO and LIFO: the units of one receipt line not yet shipped.</summary>
internal sealed class CostLayer
{
    public long ReceiptId;
    public short LineNo;
    public decimal UnitCost;
    public int Remaining;
    public bool Dirty;
}

internal sealed class OrderLine
{
    public short LineNo;
    public int ProductId;
    public int Quantity;
    public decimal UnitPrice;
}

internal sealed class OrderInfo
{
    public long Id;
    public short Loc;
    public int CustomerId;
    public DateTime OrderedAt;
    public int EnteredBy;
    public decimal Total;
    public string Status = "Open";
    public DateTime? ShippedAt;
    public int? ShippedBy;
    public DateTime? CanceledAt;
    public int? CanceledBy;
    public List<OrderLine> Lines = new();
    public bool IsNew;
}

/// <summary>A customer invoice or a receipt (supplier invoice) that is waiting to be paid.</summary>
internal sealed class Doc
{
    public long Id;
    public int PartyId;
    public short Loc;
    public long OrderId;
    public int ByUser;
    public DateTime Date;
    public DateOnly Due;
    public decimal Total;
    public decimal Paid;
    public bool LeftOut;
    public DateTime EligibleAt;
    public bool IsNew;

    public decimal Remaining => Total - Paid;

    public string Status => Paid <= 0 ? "Open" : Paid >= Total ? "Paid" : "Partially paid";
}

/// <summary>A set with O(1) add, remove and random pick.</summary>
internal sealed class RandomSet<T> where T : notnull
{
    private readonly List<T> _items = new();
    private readonly Dictionary<T, int> _index = new();

    public int Count => _items.Count;

    public bool Contains(T item) => _index.ContainsKey(item);

    public void Add(T item)
    {
        if (_index.ContainsKey(item)) return;
        _index[item] = _items.Count;
        _items.Add(item);
    }

    public void Remove(T item)
    {
        if (!_index.TryGetValue(item, out int i)) return;
        int last = _items.Count - 1;
        var moved = _items[last];
        _items[i] = moved;
        _index[moved] = i;
        _items.RemoveAt(last);
        _index.Remove(item);
    }

    public T Pick(Random r) => _items[r.Next(_items.Count)];
}

/// <summary>Deterministic hashing (string.GetHashCode is randomized per process).</summary>
internal static class StableHash
{
    public static ulong Of(string s)
    {
        ulong h = 14695981039346656037UL;
        foreach (var ch in s)
        {
            h ^= ch;
            h *= 1099511628211UL;
        }
        return Mix(h);
    }

    public static ulong Mix(ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    /// <summary>A number in [min, max] fixed by salt, key and purpose.</summary>
    public static int Range(ulong salt, long key, int purpose, int min, int max)
    {
        if (max <= min) return min;
        var h = Mix(salt ^ Mix((ulong)key * 31UL + (ulong)purpose));
        return min + (int)(h % (ulong)(max - min + 1));
    }

    /// <summary>A value in [0, 100) fixed by salt, key and purpose.</summary>
    public static double Percent(ulong salt, long key, int purpose)
        => Mix(salt ^ Mix((ulong)key * 131UL + (ulong)purpose)) % 10000UL / 100.0;
}
