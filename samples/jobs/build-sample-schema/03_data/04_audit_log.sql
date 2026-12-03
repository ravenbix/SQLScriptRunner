-- GO 3 runs the batch three times, so the audit log gets three rows.
INSERT dbo.AuditLog (Message) VALUES (N'Sample data loaded');
GO 3
