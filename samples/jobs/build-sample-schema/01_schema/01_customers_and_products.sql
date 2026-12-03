-- Run "Setup test database" first: this Job expects a new, empty ssr_sample database.
CREATE TABLE dbo.Customer
(
    CustomerId int IDENTITY PRIMARY KEY,
    Name nvarchar(100) NOT NULL,
    City nvarchar(100) NOT NULL
);
GO
CREATE TABLE dbo.Product
(
    ProductId int IDENTITY PRIMARY KEY,
    Name nvarchar(100) NOT NULL,
    Price decimal(10, 2) NOT NULL CHECK (Price >= 0)
);
