-- Roll up ordinary files by directory. Propagate hard links separately
-- with UNION so each file identity is counted once per ancestor.
CREATE TEMP TABLE Direct AS
SELECT FolderId, sum(SizeBytes) AS Logical,
    sum(CASE WHEN LinkKey IS NULL THEN PhysicalBytes ELSE 0 END) AS Allocated,
    count(*)-count(PhysicalBytes) AS Missing
FROM Files GROUP BY FolderId;

CREATE TEMP TABLE Links AS
WITH RECURSIVE linksByFolder(Id,LinkKey,Bytes) AS (
    SELECT FolderId,LinkKey,PhysicalBytes FROM Files WHERE LinkKey IS NOT NULL
    UNION
    SELECT f.ParentId,l.LinkKey,l.Bytes FROM linksByFolder l JOIN Folders f ON l.Id=f.Id
    WHERE f.ParentId IS NOT NULL
)
SELECT Id,sum(Bytes) AS Bytes FROM linksByFolder GROUP BY Id;

CREATE TEMP TABLE Totals AS
WITH RECURSIVE subtree(Id,Logical,Allocated,Missing) AS (
    SELECT FolderId,Logical,Allocated,Missing FROM Direct
    UNION ALL
    SELECT f.ParentId,s.Logical,s.Allocated,s.Missing FROM subtree s JOIN Folders f ON f.Id=s.Id
    WHERE f.ParentId IS NOT NULL
)
SELECT Id,sum(Logical) AS Logical,sum(Allocated) AS Allocated,sum(Missing) AS Missing
FROM subtree GROUP BY Id;

CREATE TEMP TABLE Sizes AS
SELECT f.Id,coalesce(d.Logical,0) AS dl,coalesce(t.Logical,0) AS tl,
    CASE WHEN coalesce(d.Missing,0)=0 THEN coalesce(d.Allocated,0)+coalesce(h.Bytes,0) END AS dp,
    CASE WHEN coalesce(t.Missing,0)=0 THEN coalesce(t.Allocated,0)+coalesce(l.Bytes,0) END AS tp
FROM Folders f LEFT JOIN Direct d ON d.FolderId=f.Id LEFT JOIN Totals t ON t.Id=f.Id
LEFT JOIN Links l ON l.Id=f.Id LEFT JOIN (
    SELECT FolderId,sum(Bytes) AS Bytes FROM (
        SELECT FolderId,LinkKey,max(PhysicalBytes) AS Bytes FROM Files
        WHERE LinkKey IS NOT NULL GROUP BY FolderId,LinkKey
    ) GROUP BY FolderId
) h ON h.FolderId=f.Id;

UPDATE Folders AS f SET (DirectBytes,TotalBytes,DirectPhysicalBytes,TotalPhysicalBytes)=(s.dl,s.tl,s.dp,s.tp)
FROM Sizes s WHERE s.Id=f.Id AND
    (f.DirectBytes,f.TotalBytes,f.DirectPhysicalBytes,f.TotalPhysicalBytes) IS NOT (s.dl,s.tl,s.dp,s.tp);
