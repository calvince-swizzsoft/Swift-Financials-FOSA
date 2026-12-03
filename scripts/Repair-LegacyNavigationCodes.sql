-- Run against the SwiftFinancials application database before migrating a
-- catalogue seeded with the legacy Control module codes.
SET XACT_ABORT ON;
SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
BEGIN TRANSACTION;

DECLARE @CodeChanges TABLE (
    OldCode int, OldAreaCode int, Description nvarchar(256), IsArea bit,
    NewCode int, NewAreaCode int
);

INSERT @CodeChanges VALUES
    (30008, 30002, N'Assets',       1, 30012, 30002),
    (30009, 30008, N'Catalogue',    0, 30013, 30012),
    (30010, 30008, N'Depreciation',  0, 30014, 30012),
    (30011, 30002, N'Inventory',    1, 30015, 30002),
    (30012, 30011, N'Catalogue',    0, 30016, 30015);

UPDATE item
SET Code = change.NewCode, AreaCode = change.NewAreaCode
FROM dbo.swiftFin_NavigationItems AS item
JOIN @CodeChanges AS change
  ON item.Code = change.OldCode
 AND item.AreaCode = change.OldAreaCode
 AND item.Description = change.Description
 AND item.IsArea = change.IsArea;

IF EXISTS (
    SELECT Code
    FROM dbo.swiftFin_NavigationItems
    GROUP BY Code
    HAVING COUNT(*) > 1
)
    THROW 51000, 'Duplicate navigation codes remain. Review the catalogue before migrating.', 1;

COMMIT TRANSACTION;
