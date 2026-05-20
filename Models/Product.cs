namespace LogginWithSeq.Models;

public sealed record Product(
    int Id,
    string Name,
    string Description,
    decimal Price,
    int Stock);

public sealed record CreateProductRequest(
    string Name,
    string Description,
    decimal Price,
    int Stock);

public sealed record UpdateProductRequest(
    string Name,
    string Description,
    decimal Price,
    int Stock);
