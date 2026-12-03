CREATE PROCEDURE dbo.AddOrder @CustomerId int, @ProductId int, @Quantity int
AS
BEGIN
    SET NOCOUNT ON;
    INSERT dbo.[Order] (CustomerId) VALUES (@CustomerId);
    INSERT dbo.OrderLine (OrderId, ProductId, Quantity) VALUES (SCOPE_IDENTITY(), @ProductId, @Quantity);
END
