# Generated SQL: EF6 against EF Core 10

Produced by `dotnet run --project tools/SqlDump`. Same database, same tables, same results
(asserted by `tests/Libraries.Net10/ProviderParityTests.cs`); only the SQL differs.

## The talk-capacity query

Seats held per talk: `Pending` and `Paid` hold a seat, `Cancelled` and `Expired` do not. This is the
most-executed query in the application (dashboard, admin talk list, the wizard's talk picker, the
nightly report).

### EF6

```sql
SELECT 
    [GroupBy1].[K1] AS [TalkId], 
    [GroupBy1].[A1] AS [C1]
    FROM ( SELECT 
        [Extent1].[TalkId] AS [K1], 
        COUNT(1) AS [A1]
        FROM  [dbo].[RegistrationTalks] AS [Extent1]
        INNER JOIN [dbo].[Registrations] AS [Extent2] ON [Extent1].[RegistrationId] = [Extent2].[Id]
        WHERE (0 = [Extent2].[Status]) OR (1 = [Extent2].[Status])
        GROUP BY [Extent1].[TalkId]
    )  AS [GroupBy1]
```

### EF Core 10

```sql
SELECT [r].[TalkId], COUNT(*) AS [Count]
FROM [RegistrationTalks] AS [r]
INNER JOIN [Registrations] AS [r0] ON [r].[RegistrationId] = [r0].[Id]
WHERE [r0].[Status] IN (0, 1)
GROUP BY [r].[TalkId]
```

## The registrations list (with the attendee joined)

### EF6

```sql
SELECT TOP (200) 
    [Extent1].[Id] AS [Id], 
    [Extent1].[ReferenceCode] AS [ReferenceCode], 
    [Extent1].[AttendeeId] AS [AttendeeId], 
    [Extent1].[TicketType] AS [TicketType], 
    [Extent1].[Status] AS [Status], 
    [Extent1].[TotalAmount] AS [TotalAmount], 
    [Extent1].[CreatedUtc] AS [CreatedUtc], 
    [Extent1].[ConfirmedUtc] AS [ConfirmedUtc], 
    [Extent1].[ConfirmationSentUtc] AS [ConfirmationSentUtc], 
    [Extent2].[Id] AS [Id1], 
    [Extent2].[FirstName] AS [FirstName], 
    [Extent2].[LastName] AS [LastName], 
    [Extent2].[Email] AS [Email], 
    [Extent2].[Company] AS [Company], 
    [Extent2].[JobTitle] AS [JobTitle], 
    [Extent2].[DietaryRequirements] AS [DietaryRequirements], 
    [Extent2].[CreatedUtc] AS [CreatedUtc1]
    FROM  [dbo].[Registrations] AS [Extent1]
    INNER JOIN [dbo].[Attendees] AS [Extent2] ON [Extent1].[AttendeeId] = [Extent2].[Id]
    WHERE 1 = [Extent1].[Status]
    ORDER BY [Extent1].[CreatedUtc] DESC, [Extent1].[Id] DESC
```

### EF Core 10

```sql
DECLARE @p int = 200;
DECLARE @status_Value int = 1;

SELECT [r0].[Id], [r0].[AttendeeId], [r0].[ConfirmationSentUtc], [r0].[ConfirmedUtc], [r0].[CreatedUtc], [r0].[ReferenceCode], [r0].[Status], [r0].[TicketType], [r0].[TotalAmount], [a].[Id], [a].[Company], [a].[CreatedUtc], [a].[DietaryRequirements], [a].[Email], [a].[FirstName], [a].[JobTitle], [a].[LastName]
FROM (
    SELECT TOP(@p) [r].[Id], [r].[AttendeeId], [r].[ConfirmationSentUtc], [r].[ConfirmedUtc], [r].[CreatedUtc], [r].[ReferenceCode], [r].[Status], [r].[TicketType], [r].[TotalAmount]
    FROM [Registrations] AS [r]
    WHERE [r].[Status] = @status_Value
    ORDER BY [r].[CreatedUtc] DESC, [r].[Id] DESC
) AS [r0]
INNER JOIN [Attendees] AS [a] ON [r0].[AttendeeId] = [a].[Id]
ORDER BY [r0].[CreatedUtc] DESC, [r0].[Id] DESC
```
