using BuildingBlocks.Domain;

namespace BuildingBlocks.Domain.Tests;

public sealed class EntityTests
{
    private sealed class Product(Guid id) : Entity<Guid>(id);

    private sealed class Customer(Guid id) : Entity<Guid>(id);

    [Fact]
    public void Entities_with_same_id_and_type_are_equal()
    {
        var id = Guid.NewGuid();

        var a = new Product(id);
        var b = new Product(id);

        a.ShouldBe(b);
        (a == b).ShouldBeTrue();
        a.GetHashCode().ShouldBe(b.GetHashCode());
    }

    [Fact]
    public void Entities_with_different_ids_are_not_equal()
    {
        (new Product(Guid.NewGuid()) == new Product(Guid.NewGuid())).ShouldBeFalse();
    }

    [Fact]
    public void Entities_of_different_types_with_same_id_are_not_equal()
    {
        var id = Guid.NewGuid();

        new Product(id).Equals(new Customer(id)).ShouldBeFalse();
    }

    [Fact]
    public void Entity_is_not_equal_to_null()
    {
        var product = new Product(Guid.NewGuid());

        product.Equals(null).ShouldBeFalse();
        (product == null).ShouldBeFalse();
    }
}
