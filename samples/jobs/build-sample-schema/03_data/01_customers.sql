-- UTF-8 without a byte order mark: the accented names must arrive unchanged.
INSERT dbo.Customer (Name, City) VALUES
    (N'Zoë Lefèvre', N'Montréal'),
    (N'Ana Souza', N'São Paulo'),
    (N'Lars Øberg', N'Göteborg');
PRINT 'Added 3 customers.';
