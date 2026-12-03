CREATE VIEW dbo.OrderTotal
AS
SELECT o.OrderId, c.Name AS Customer, SUM(l.Quantity * p.Price) AS Total
FROM dbo.[Order] AS o
JOIN dbo.Customer AS c ON c.CustomerId = o.CustomerId
JOIN dbo.OrderLine AS l ON l.OrderId = o.OrderId
JOIN dbo.Product AS p ON p.ProductId = l.ProductId
GROUP BY o.OrderId, c.Name;
