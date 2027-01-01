-- Only an enumerated parent can establish that an entry disappeared.
CREATE TEMP TABLE Gone(Id INTEGER PRIMARY KEY);
INSERT INTO Gone
WITH RECURSIVE removed(Id) AS (
    SELECT f.Id FROM Folders f JOIN Folders parent ON parent.Id=f.ParentId
    JOIN Scanned p ON p.Path=parent.Path AND p.Complete=1
    WHERE NOT EXISTS (SELECT 1 FROM Scanned s WHERE s.Path=f.Path)
      AND NOT EXISTS (SELECT 1 FROM Problems e WHERE e.Path=f.Path)
    UNION ALL
    SELECT f.Id FROM Folders f JOIN removed r ON r.Id=f.ParentId
) SELECT Id FROM removed;

DELETE FROM Files
WHERE FolderId IN (SELECT Id FROM Gone)
   OR (FolderId IN (SELECT f.Id FROM Folders f JOIN Scanned s ON s.Path=f.Path WHERE s.Complete=1)
       AND NOT EXISTS (SELECT 1 FROM Observed o WHERE o.Path=Files.Path)
       AND NOT EXISTS (SELECT 1 FROM Problems e WHERE e.Path=Files.Path));
INSERT INTO Counts VALUES ('deleted',changes());
DELETE FROM Folders WHERE Id IN (SELECT Id FROM Gone);

INSERT INTO Folders(Path,DirectBytes,TotalBytes,Attributes, AttributeNames, CreatedUtc, ModifiedUtc, OwnerId, OwnerName, GroupId, Permissions)
SELECT Path,0,0,Attributes, AttributeNames, CreatedUtc, ModifiedUtc, OwnerId, OwnerName, GroupId, Permissions FROM Scanned WHERE true
ON CONFLICT(Path) DO UPDATE SET
    Attributes=excluded.Attributes,
    AttributeNames=excluded.AttributeNames,
    CreatedUtc=excluded.CreatedUtc,
    ModifiedUtc=excluded.ModifiedUtc,
    OwnerId=excluded.OwnerId,
    OwnerName=excluded.OwnerName,
    GroupId=excluded.GroupId,
    Permissions=excluded.Permissions
WHERE excluded.Attributes IS NOT NULL AND
    (Attributes, AttributeNames, CreatedUtc, ModifiedUtc, OwnerId, OwnerName, GroupId, Permissions) IS NOT (excluded.Attributes, excluded.AttributeNames, excluded.CreatedUtc, excluded.ModifiedUtc, excluded.OwnerId, excluded.OwnerName, excluded.GroupId, excluded.Permissions);

CREATE TEMP TABLE Mapping(ScanId INTEGER PRIMARY KEY, Id INTEGER, ParentId INTEGER);
INSERT INTO Mapping
SELECT s.Id,f.Id,CASE WHEN s.ParentId IS NULL THEN f.ParentId ELSE p.Id END FROM Scanned s JOIN Folders f ON f.Path=s.Path
LEFT JOIN Scanned a ON a.Id=s.ParentId LEFT JOIN Folders p ON p.Path=a.Path;
UPDATE Folders AS f SET ParentId=m.ParentId FROM Mapping m
WHERE f.Id=m.Id AND f.ParentId IS NOT m.ParentId;

DELETE FROM Issues WHERE FolderId IN (SELECT Id FROM Mapping UNION SELECT Id FROM Gone);
INSERT INTO Issues SELECT m.Id,e.Path,e.Message FROM Problems e JOIN Mapping m ON m.ScanId=e.FolderId;

INSERT INTO Counts SELECT 'added',count(*) FROM Observed o WHERE NOT EXISTS
    (SELECT 1 FROM Files f WHERE f.Path=o.Path);

INSERT INTO Files(FolderId,Path,SizeBytes,PhysicalBytes, LinkKey, Attributes, AttributeNames, CreatedUtc, ModifiedUtc, OwnerId, OwnerName, GroupId, Permissions)
SELECT m.Id,o.Path,o.SizeBytes,o.PhysicalBytes, o.LinkKey, o.Attributes, o.AttributeNames, o.CreatedUtc, o.ModifiedUtc, o.OwnerId, o.OwnerName, o.GroupId, o.Permissions
FROM Observed o JOIN Mapping m ON m.ScanId=o.FolderId WHERE true
ON CONFLICT(Path) DO UPDATE SET
    FolderId=excluded.FolderId,
    SizeBytes=excluded.SizeBytes,
    PhysicalBytes=excluded.PhysicalBytes,
    LinkKey=excluded.LinkKey,
    Attributes=excluded.Attributes,
    AttributeNames=excluded.AttributeNames,
    CreatedUtc=excluded.CreatedUtc,
    ModifiedUtc=excluded.ModifiedUtc,
    OwnerId=excluded.OwnerId,
    OwnerName=excluded.OwnerName,
    GroupId=excluded.GroupId,
    Permissions=excluded.Permissions
WHERE (FolderId,SizeBytes,PhysicalBytes, LinkKey, Attributes, AttributeNames, CreatedUtc, ModifiedUtc, OwnerId, OwnerName, GroupId, Permissions)
    IS NOT (excluded.FolderId,excluded.SizeBytes,excluded.PhysicalBytes, excluded.LinkKey, excluded.Attributes, excluded.AttributeNames, excluded.CreatedUtc, excluded.ModifiedUtc, excluded.OwnerId, excluded.OwnerName, excluded.GroupId, excluded.Permissions);
INSERT INTO Counts SELECT 'updated',changes()-Value FROM Counts WHERE Name='added';
