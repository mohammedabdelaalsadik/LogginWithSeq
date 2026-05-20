using LogginWithSeq.Models;

namespace LogginWithSeq.Services;

public sealed class InMemoryProductRepository : IProductRepository
{
    private readonly object _lock = new();
    private readonly Dictionary<int, Product> _products = new()
    {
        [1] = new Product(1, "Mechanical Keyboard", "Compact keyboard with tactile switches", 129.99m, 25),
        [2] = new Product(2, "USB-C Dock", "Multi-port dock with HDMI and Ethernet", 89.50m, 40),
        [3] = new Product(3, "Noise Cancelling Headphones", "Wireless over-ear headphones", 199.00m, 12)
    };

    private int _nextId = 4;

    public IReadOnlyCollection<Product> GetAll()
    {
        lock (_lock)
        {
            return _products.Values.OrderBy(product => product.Id).ToArray();
        }
    }

    public Product? GetById(int id)
    {
        lock (_lock)
        {
            return _products.GetValueOrDefault(id);
        }
    }

    public Product Add(CreateProductRequest request)
    {
        lock (_lock)
        {
            var product = new Product(_nextId++, request.Name, request.Description, request.Price, request.Stock);
            _products[product.Id] = product;
            return product;
        }
    }

    public Product? Update(int id, UpdateProductRequest request)
    {
        lock (_lock)
        {
            if (!_products.ContainsKey(id))
            {
                return null;
            }

            var product = new Product(id, request.Name, request.Description, request.Price, request.Stock);
            _products[id] = product;
            return product;
        }
    }

    public bool Delete(int id)
    {
        lock (_lock)
        {
            return _products.Remove(id);
        }
    }
}
