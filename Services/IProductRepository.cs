using LogginWithSeq.Models;

namespace LogginWithSeq.Services;

public interface IProductRepository
{
    IReadOnlyCollection<Product> GetAll();

    Product? GetById(int id);

    Product Add(CreateProductRequest request);

    Product? Update(int id, UpdateProductRequest request);

    bool Delete(int id);
}
