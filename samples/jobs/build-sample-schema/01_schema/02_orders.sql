CREATE TABLE dbo.[Order]
(
    OrderId int IDENTITY PRIMARY KEY,
    CustomerId int NOT NULL REFERENCES dbo.Customer (CustomerId),
    OrderedAt datetime2(0) NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
CREATE TABLE dbo.OrderLine
(
    OrderId int NOT NULL REFERENCES dbo.[Order] (OrderId),
    ProductId int NOT NULL REFERENCES dbo.Product (ProductId),
    Quantity int NOT NULL CHECK (Quantity > 0),
    PRIMARY KEY (OrderId, ProductId)
);
