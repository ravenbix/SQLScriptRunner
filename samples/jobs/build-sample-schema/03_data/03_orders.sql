EXEC dbo.AddOrder @CustomerId = 1, @ProductId = 1, @Quantity = 2;
EXEC dbo.AddOrder @CustomerId = 2, @ProductId = 3, @Quantity = 1;
EXEC dbo.AddOrder @CustomerId = 3, @ProductId = 2, @Quantity = 4;
PRINT 'Added 3 orders.';
