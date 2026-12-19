using System;

namespace BetterJoy.Platform;

public class ThirdPartyControllerEntry
{
    public readonly string Manufacturer;
    public readonly string Product;
    public readonly ushort VendorId;
    public readonly ushort ProductId;
    public readonly string SerialNumber;
    public byte Type;
    private string? _name;

    public ThirdPartyControllerEntry(string manufacturer, string product, ushort vendorId, ushort productId, string serialNumber, byte type)
    {
        Manufacturer = manufacturer;
        Product = product;
        VendorId = vendorId;
        ProductId = productId;
        SerialNumber = serialNumber;
        Type = type;
    }

    public override bool Equals(object? obj)
    {
        if (obj is not ThirdPartyControllerEntry other)
        {
            return false;
        }

        return other.Manufacturer == Manufacturer &&
               other.Product == Product &&
               other.VendorId == VendorId &&
               other.ProductId == ProductId &&
               other.SerialNumber == SerialNumber;
    }

    public override int GetHashCode()
        => Tuple.Create(Manufacturer, Product, VendorId, ProductId, SerialNumber).GetHashCode();

    public override string ToString()
    {
        if (_name == null)
        {
            _name = string.IsNullOrEmpty(Product) ? "Unknown" : $"{Manufacturer} {Product}".Trim();
            _name += $" (V{VendorId:X2} P{ProductId:X2}";
            if (!string.IsNullOrEmpty(SerialNumber))
            {
                _name += $" S{SerialNumber}";
            }
            _name += ")";
        }

        return _name;
    }

    public string Serialise() => $"{Manufacturer}|{Product}|{VendorId}|{ProductId}|{SerialNumber}|{Type}";
}
