/* This comment holds a line with only GO on it. It must not split the batch:
GO
*/
CREATE TABLE dbo.Note
(
    NoteId int IDENTITY PRIMARY KEY,
    Body nvarchar(200) NOT NULL
);
GO
-- The GO line inside this string must not split the batch either.
INSERT dbo.Note (Body) VALUES (N'Line one
GO
Line three');
GO
CREATE TABLE dbo.AuditLog
(
    AuditLogId int IDENTITY PRIMARY KEY,
    Message nvarchar(200) NOT NULL
);
