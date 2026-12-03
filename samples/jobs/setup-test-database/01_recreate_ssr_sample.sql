-- Runs against master. Drops ssr_sample and creates it again, empty. Every connection to ssr_sample is closed first.
IF DB_ID(N'ssr_sample') IS NOT NULL
BEGIN
    ALTER DATABASE ssr_sample SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE ssr_sample;
END
GO
CREATE DATABASE ssr_sample;
GO
PRINT 'ssr_sample is new and empty.';
