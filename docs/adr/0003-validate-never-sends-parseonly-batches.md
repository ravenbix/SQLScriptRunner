# Validate never sends a batch that changes PARSEONLY

Validation sends each batch to the target server with `SET PARSEONLY ON`, so the server checks its syntax and executes nothing. A batch that contains `SET PARSEONLY OFF` turns the check off, and the server then executes its later statements during a Validation. So Validation marks every batch that uses `PARSEONLY` outside comments and strings as Invalid and never sends it. While **Validate before running** is on, such a script cannot start. A contract test against a real SQL Server proves that a Validation executes nothing.

## Considered Options

- **Send the batch and trust the scripts**: it lets every valid script start, but one script can make a Validation change the target database.
- **Remove only `SET PARSEONLY OFF` from the batch**: it keeps the check on, but the tool then validates text that differs from the file, and the parser must be complete for every form of the statement.
