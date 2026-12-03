/* ============================================================
   独立数据库更新库初始化脚本
   适用：SQL Server 2008 R2 及以上；Navicat 查询窗口直接执行
   说明：先在目标实例创建空数据库并选中，再执行本脚本。
         脚本不依赖 GO 或 SQLCMD 模式。
   ============================================================ */

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;

IF DB_NAME() IN (N'master', N'model', N'msdb', N'tempdb')
BEGIN
    RAISERROR(N'请在专用的更新库中执行本脚本，不要在当前系统库执行。', 16, 1);
    RETURN;
END;

BEGIN TRY
BEGIN TRANSACTION;

/* ---------- 1. 表结构 ---------- */

IF OBJECT_ID(N'dbo.UpdateTarget', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.UpdateTarget
    (
        TargetId          uniqueidentifier NOT NULL,
        HospitalCode      nvarchar(50)     NOT NULL,
        SoftwareCode      nvarchar(50)     NOT NULL,
        DisplayName       nvarchar(200)    NOT NULL,
        MainExecutable    nvarchar(260)    NOT NULL,
        MainVersionMin    nvarchar(50)     NULL,
        MainVersionMax    nvarchar(50)     NULL,
        ManagedFilesJson  nvarchar(max)    NOT NULL,
        Enabled           bit              NOT NULL CONSTRAINT DF_UpdateTarget_Enabled DEFAULT (1),
        CreatedUtc        datetime2(3)     NOT NULL CONSTRAINT DF_UpdateTarget_CreatedUtc DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_UpdateTarget PRIMARY KEY (TargetId),
        CONSTRAINT UQ_UpdateTarget_Code UNIQUE (HospitalCode, SoftwareCode)
    );
END;

IF OBJECT_ID(N'dbo.CurrentRelease', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CurrentRelease
    (
        TargetId       uniqueidentifier NOT NULL,
        ReleaseNo      bigint           NOT NULL,
        PublishUtc     datetime2(3)     NOT NULL,
        Publisher      sysname          NOT NULL,
        Description    nvarchar(1000)   NULL,
        Manifest       varbinary(max)   NOT NULL,
        Signature      varbinary(512)   NOT NULL,
        ManifestHash   binary(32)       NOT NULL,
        PackageLength  bigint           NOT NULL,
        PackageHash    binary(32)       NOT NULL,
        Package        varbinary(max)   NOT NULL,
        Status         tinyint          NOT NULL CONSTRAINT DF_CurrentRelease_Status DEFAULT (1),
        RequestId      uniqueidentifier NULL,
        CONSTRAINT PK_CurrentRelease PRIMARY KEY (TargetId),
        CONSTRAINT FK_CurrentRelease_Target FOREIGN KEY (TargetId) REFERENCES dbo.UpdateTarget(TargetId)
    );
END;

IF OBJECT_ID(N'dbo.ArchivedRelease', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ArchivedRelease (
        TargetId uniqueidentifier NOT NULL, ReleaseNo bigint NOT NULL, PublishUtc datetime2(3) NOT NULL,
        Status tinyint NOT NULL, Manifest varbinary(max) NOT NULL, Signature varbinary(512) NOT NULL,
        Package varbinary(max) NOT NULL, Retained nvarchar(max) NULL,
        PRIMARY KEY (TargetId,ReleaseNo)
    );
END;

IF OBJECT_ID(N'dbo.ReleaseHistory', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ReleaseHistory
    (
        HistoryId     bigint IDENTITY(1,1) NOT NULL,
        TargetId      uniqueidentifier     NOT NULL,
        ReleaseNo     bigint               NOT NULL,
        Publisher     sysname              NOT NULL,
        PublishUtc    datetime2(3)         NOT NULL CONSTRAINT DF_ReleaseHistory_PublishUtc DEFAULT (SYSUTCDATETIME()),
        ManifestHash  binary(32)           NULL,
        PackageLength bigint               NULL,
        Result        nvarchar(200)        NULL,
        HostName      sysname              NULL,
        RequestId     uniqueidentifier     NULL,
        CONSTRAINT PK_ReleaseHistory PRIMARY KEY (HistoryId),
        CONSTRAINT FK_ReleaseHistory_Target FOREIGN KEY (TargetId) REFERENCES dbo.UpdateTarget(TargetId)
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_ReleaseHistory_RequestId' AND object_id = OBJECT_ID(N'dbo.ReleaseHistory'))
BEGIN
    CREATE UNIQUE INDEX UX_ReleaseHistory_RequestId ON dbo.ReleaseHistory(RequestId) WHERE RequestId IS NOT NULL;
END;

IF OBJECT_ID(N'dbo.TargetAuthorization', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TargetAuthorization
    (
        PrincipalName nvarchar(256)    NOT NULL,
        TargetId      uniqueidentifier NOT NULL,
        CanRead       bit              NOT NULL CONSTRAINT DF_TargetAuthorization_CanRead DEFAULT (0),
        CanPublish    bit              NOT NULL CONSTRAINT DF_TargetAuthorization_CanPublish DEFAULT (0),
        GrantedBy     sysname          NOT NULL,
        GrantedAt     datetime2(3)     NOT NULL CONSTRAINT DF_TargetAuthorization_GrantedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_TargetAuthorization PRIMARY KEY (PrincipalName, TargetId),
        CONSTRAINT FK_TargetAuthorization_Target FOREIGN KEY (TargetId) REFERENCES dbo.UpdateTarget(TargetId)
    );
END;

IF OBJECT_ID(N'dbo.SchemaVersion', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SchemaVersion
    (
        Version    int          NOT NULL,
        UpdatedUtc datetime2(3) NOT NULL CONSTRAINT DF_SchemaVersion_UpdatedUtc DEFAULT (SYSUTCDATETIME())
    );
    INSERT dbo.SchemaVersion(Version) VALUES (1);
END;

/* ---------- 2. 角色 ---------- */

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'HOHUpdateTerminal' AND type = 'R')
    EXEC(N'CREATE ROLE HOHUpdateTerminal AUTHORIZATION dbo;');

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'HOHUpdatePublisher' AND type = 'R')
    EXEC(N'CREATE ROLE HOHUpdatePublisher AUTHORIZATION dbo;');

/* ---------- 3. 过程 ---------- */

IF OBJECT_ID(N'dbo.usp_GetCurrentRelease', N'P') IS NOT NULL DROP PROCEDURE dbo.usp_GetCurrentRelease;
EXEC(N'
CREATE PROCEDURE dbo.usp_GetCurrentRelease
    @TargetId uniqueidentifier,
    @IncludeWithdrawn bit = 0
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS
    (
        SELECT 1 FROM dbo.TargetAuthorization
        WHERE TargetId = @TargetId
          AND PrincipalName = ORIGINAL_LOGIN()
          AND (CanPublish = 1 OR (CanRead = 1 AND @IncludeWithdrawn = 0))
    )
    BEGIN
        RAISERROR(N''无权读取该发布目标。'', 16, 1);
        RETURN;
    END;

    SELECT TargetId, ReleaseNo, PublishUtc, ManifestHash, PackageLength, Status
    FROM dbo.CurrentRelease
    WHERE TargetId = @TargetId AND (Status = 1 OR @IncludeWithdrawn = 1);
END;
');
GRANT EXECUTE ON dbo.usp_GetCurrentRelease TO HOHUpdateTerminal;
GRANT EXECUTE ON dbo.usp_GetCurrentRelease TO HOHUpdatePublisher;

IF OBJECT_ID(N'dbo.usp_GetReleasePackage', N'P') IS NOT NULL DROP PROCEDURE dbo.usp_GetReleasePackage;
EXEC(N'
CREATE PROCEDURE dbo.usp_GetReleasePackage
    @TargetId  uniqueidentifier,
    @ReleaseNo bigint
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS
    (
        SELECT 1 FROM dbo.TargetAuthorization
        WHERE TargetId = @TargetId
          AND PrincipalName = ORIGINAL_LOGIN()
          AND (CanRead = 1 OR CanPublish = 1)
    )
    BEGIN
        RAISERROR(N''无权下载该发布目标。'', 16, 1);
        RETURN;
    END;

    IF NOT EXISTS
    (
        SELECT 1 FROM dbo.CurrentRelease
        WHERE TargetId = @TargetId AND ReleaseNo = @ReleaseNo AND Status = 1
    )
    BEGIN
        RAISERROR(N''该发布编号已不可下载，请刷新后重试。'', 16, 1);
        RETURN;
    END;

    SELECT TargetId, ReleaseNo, PublishUtc, ManifestHash, PackageLength, Status,
           Manifest, Signature, PackageHash, Package
    FROM dbo.CurrentRelease
    WHERE TargetId = @TargetId AND ReleaseNo = @ReleaseNo AND Status = 1;
END;
');
GRANT EXECUTE ON dbo.usp_GetReleasePackage TO HOHUpdateTerminal;
GRANT EXECUTE ON dbo.usp_GetReleasePackage TO HOHUpdatePublisher;

IF OBJECT_ID(N'dbo.usp_PublishRelease', N'P') IS NOT NULL DROP PROCEDURE dbo.usp_PublishRelease;
EXEC(N'
CREATE PROCEDURE dbo.usp_PublishRelease
    @TargetId          uniqueidentifier,
    @ExpectedReleaseNo bigint,
    @NewReleaseNo      bigint,
    @Description       nvarchar(1000),
    @Manifest          varbinary(max),
    @Signature         varbinary(512),
    @ManifestHash      binary(32),
    @PackageLength     bigint,
    @PackageHash       binary(32),
    @Package           varbinary(max),
    @RequestId         uniqueidentifier = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF NOT EXISTS
    (
        SELECT 1 FROM dbo.TargetAuthorization
        WHERE TargetId = @TargetId
          AND PrincipalName = ORIGINAL_LOGIN()
          AND CanPublish = 1
    )
    BEGIN
        RAISERROR(N''无权发布该目标。'', 16, 1);
        RETURN;
    END;

    IF @NewReleaseNo <> @ExpectedReleaseNo + 1
    BEGIN
        RAISERROR(N''新发布编号必须等于所见编号加一。'', 16, 1);
        RETURN;
    END;

    IF @PackageLength <= 0 OR DATALENGTH(@Package) <> @PackageLength
    BEGIN
        RAISERROR(N''包长度与包内容不一致。'', 16, 1);
        RETURN;
    END;

    IF @PackageLength > 33554432
    BEGIN
        RAISERROR(N''更新包超过 32 MiB 限制。'', 16, 1);
        RETURN;
    END;

    IF @RequestId IS NOT NULL AND EXISTS
       (SELECT 1 FROM dbo.ReleaseHistory WHERE RequestId = @RequestId)
    BEGIN
        RETURN;
    END;

    BEGIN TRY
        BEGIN TRANSACTION;

        IF EXISTS (SELECT 1 FROM dbo.CurrentRelease WITH (UPDLOCK, HOLDLOCK) WHERE TargetId = @TargetId)
        BEGIN
            UPDATE dbo.CurrentRelease
               SET ReleaseNo = @NewReleaseNo,
                   PublishUtc = SYSUTCDATETIME(),
                   Publisher = SUSER_SNAME(),
                   Description = @Description,
                   Manifest = @Manifest,
                   Signature = @Signature,
                   ManifestHash = @ManifestHash,
                   PackageLength = @PackageLength,
                   PackageHash = @PackageHash,
                   Package = @Package,
                   Status = 1,
                   RequestId = @RequestId
            OUTPUT deleted.TargetId,deleted.ReleaseNo,deleted.PublishUtc,deleted.Status,
                   deleted.Manifest,deleted.Signature,deleted.Package
            INTO dbo.ArchivedRelease(TargetId,ReleaseNo,PublishUtc,Status,Manifest,Signature,Package)
             WHERE TargetId = @TargetId AND ReleaseNo = @ExpectedReleaseNo;

            IF @@ROWCOUNT <> 1
            BEGIN
                RAISERROR(N''发布冲突：当前编号已变化，请刷新后重试。'', 16, 1);
            END;
        END
        ELSE
        BEGIN
            IF @ExpectedReleaseNo <> 0 OR @NewReleaseNo <> 1
            BEGIN
                RAISERROR(N''首次发布必须使用编号 1。'', 16, 1);
            END;

            INSERT dbo.CurrentRelease
            (
                TargetId, ReleaseNo, PublishUtc, Publisher, Description,
                Manifest, Signature, ManifestHash, PackageLength, PackageHash, Package, Status, RequestId
            )
            VALUES
            (
                @TargetId, 1, SYSUTCDATETIME(), SUSER_SNAME(), @Description,
                @Manifest, @Signature, @ManifestHash, @PackageLength, @PackageHash, @Package, 1, @RequestId
            );
        END;

        INSERT dbo.ReleaseHistory
        (
            TargetId, ReleaseNo, Publisher, ManifestHash, PackageLength, Result, HostName, RequestId
        )
        VALUES
        (
            @TargetId, @NewReleaseNo, SUSER_SNAME(), @ManifestHash, @PackageLength, N''published'', HOST_NAME(), @RequestId
        );

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        DECLARE @ErrorMessage nvarchar(2048);
        SET @ErrorMessage = ERROR_MESSAGE();
        RAISERROR(@ErrorMessage, 16, 1);
    END CATCH;
END;
');
GRANT EXECUTE ON dbo.usp_PublishRelease TO HOHUpdatePublisher;

IF OBJECT_ID(N'dbo.usp_RegisterTarget', N'P') IS NOT NULL DROP PROCEDURE dbo.usp_RegisterTarget;
EXEC(N'
CREATE PROCEDURE dbo.usp_RegisterTarget
    @TargetId         uniqueidentifier,
    @HospitalCode     nvarchar(50),
    @SoftwareCode     nvarchar(50),
    @DisplayName      nvarchar(200),
    @MainExecutable   nvarchar(260),
    @MainVersionMin   nvarchar(50),
    @MainVersionMax   nvarchar(50),
    @ManagedFilesJson nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;
    IF IS_SRVROLEMEMBER(N''sysadmin'') <> 1 AND IS_ROLEMEMBER(N''db_owner'') <> 1
    BEGIN
        RAISERROR(N''只有数据库管理员可以登记发布目标。'', 16, 1);
        RETURN;
    END;

    IF EXISTS (SELECT 1 FROM dbo.UpdateTarget WHERE TargetId = @TargetId)
    BEGIN
        UPDATE dbo.UpdateTarget
           SET HospitalCode = @HospitalCode,
               SoftwareCode = @SoftwareCode,
               DisplayName = @DisplayName,
               MainExecutable = @MainExecutable,
               MainVersionMin = @MainVersionMin,
               MainVersionMax = @MainVersionMax,
               ManagedFilesJson = @ManagedFilesJson
         WHERE TargetId = @TargetId;
    END
    ELSE
    BEGIN
        INSERT dbo.UpdateTarget
        (
            TargetId, HospitalCode, SoftwareCode, DisplayName, MainExecutable,
            MainVersionMin, MainVersionMax, ManagedFilesJson, Enabled
        )
        VALUES
        (
            @TargetId, @HospitalCode, @SoftwareCode, @DisplayName, @MainExecutable,
            @MainVersionMin, @MainVersionMax, @ManagedFilesJson, 1
        );
    END;
END;
');
GRANT EXECUTE ON dbo.usp_RegisterTarget TO HOHUpdatePublisher;

IF OBJECT_ID(N'dbo.usp_GrantTargetAccess', N'P') IS NOT NULL DROP PROCEDURE dbo.usp_GrantTargetAccess;
EXEC(N'
CREATE PROCEDURE dbo.usp_GrantTargetAccess
    @PrincipalName nvarchar(256),
    @TargetId      uniqueidentifier,
    @CanRead       bit,
    @CanPublish    bit
AS
BEGIN
    SET NOCOUNT ON;
    IF IS_SRVROLEMEMBER(N''sysadmin'') <> 1 AND IS_ROLEMEMBER(N''db_owner'') <> 1
    BEGIN
        RAISERROR(N''只有数据库管理员可以修改目标授权。'', 16, 1);
        RETURN;
    END;

    IF EXISTS (SELECT 1 FROM dbo.TargetAuthorization WHERE PrincipalName = @PrincipalName AND TargetId = @TargetId)
    BEGIN
        UPDATE dbo.TargetAuthorization
           SET CanRead = @CanRead,
               CanPublish = @CanPublish,
               GrantedBy = SUSER_SNAME(),
               GrantedAt = SYSUTCDATETIME()
         WHERE PrincipalName = @PrincipalName AND TargetId = @TargetId;
    END
    ELSE
    BEGIN
        INSERT dbo.TargetAuthorization
        (
            PrincipalName, TargetId, CanRead, CanPublish, GrantedBy, GrantedAt
        )
        VALUES
        (
            @PrincipalName, @TargetId, @CanRead, @CanPublish, SUSER_SNAME(), SYSUTCDATETIME()
        );
    END;
END;
');
GRANT EXECUTE ON dbo.usp_GrantTargetAccess TO HOHUpdatePublisher;

IF OBJECT_ID(N'dbo.usp_WithdrawRelease', N'P') IS NOT NULL DROP PROCEDURE dbo.usp_WithdrawRelease;
EXEC(N'
CREATE PROCEDURE dbo.usp_WithdrawRelease
    @TargetId  uniqueidentifier,
    @ReleaseNo bigint
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS
    (
        SELECT 1 FROM dbo.TargetAuthorization
        WHERE TargetId = @TargetId
          AND PrincipalName = ORIGINAL_LOGIN()
          AND CanPublish = 1
    )
    BEGIN
        RAISERROR(N''无权撤回该目标。'', 16, 1);
        RETURN;
    END;

    UPDATE dbo.CurrentRelease
       SET Status = 0
     WHERE TargetId = @TargetId AND ReleaseNo = @ReleaseNo;

    IF @@ROWCOUNT = 1
    BEGIN
        INSERT dbo.ReleaseHistory(TargetId, ReleaseNo, Publisher, Result, HostName)
        VALUES(@TargetId, @ReleaseNo, SUSER_SNAME(), N''withdrawn'', HOST_NAME());
    END;
END;
');
GRANT EXECUTE ON dbo.usp_WithdrawRelease TO HOHUpdatePublisher;

IF OBJECT_ID(N'dbo.usp_GetTargetList', N'P') IS NOT NULL DROP PROCEDURE dbo.usp_GetTargetList;
EXEC(N'
CREATE PROCEDURE dbo.usp_GetTargetList
AS
BEGIN
    SET NOCOUNT ON;
    SELECT t.TargetId, t.HospitalCode, t.SoftwareCode, t.DisplayName, t.MainExecutable,
           t.MainVersionMin, t.MainVersionMax, t.ManagedFilesJson,
           a.CanRead, a.CanPublish,
           CAST(CASE WHEN a.CanRead = 1
                 AND ISNULL(IS_SRVROLEMEMBER(N''sysadmin''), 1) = 0
                 AND ISNULL(IS_ROLEMEMBER(N''db_owner''), 1) = 0
                 AND ISNULL(IS_ROLEMEMBER(N''HOHUpdatePublisher''), 1) = 0
                 AND NOT EXISTS
                 (
                     SELECT 1 FROM dbo.TargetAuthorization p
                     WHERE p.PrincipalName = ORIGINAL_LOGIN() AND p.CanPublish = 1
                 )
                THEN 1 ELSE 0 END AS bit) AS CanConfigureTerminal
    FROM dbo.UpdateTarget t
    LEFT JOIN dbo.TargetAuthorization a
      ON a.TargetId = t.TargetId AND a.PrincipalName = ORIGINAL_LOGIN()
    WHERE t.Enabled = 1
      AND (a.CanRead = 1 OR a.CanPublish = 1 OR IS_SRVROLEMEMBER(N''sysadmin'') = 1 OR IS_ROLEMEMBER(N''db_owner'') = 1);
END;
');
GRANT EXECUTE ON dbo.usp_GetTargetList TO HOHUpdateTerminal;
GRANT EXECUTE ON dbo.usp_GetTargetList TO HOHUpdatePublisher;

IF OBJECT_ID(N'dbo.usp_ManageFileHistory', N'P') IS NOT NULL DROP PROCEDURE dbo.usp_ManageFileHistory;
EXEC(N'
CREATE PROCEDURE dbo.usp_ManageFileHistory
    @TargetId uniqueidentifier, @Action varchar(10),
    @ReleaseNo bigint = NULL, @Retained nvarchar(max) = NULL, @Package varbinary(max) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR NOT EXISTS (SELECT 1 FROM dbo.TargetAuthorization
        WHERE TargetId=@TargetId AND PrincipalName=ORIGINAL_LOGIN() AND CanPublish=1)
    BEGIN
        RAISERROR(N''需要该软件的发布权限和活动事务。'',16,1);
        RETURN;
    END;
    DECLARE @Current bigint;
    SELECT @Current=ReleaseNo FROM dbo.CurrentRelease WITH (UPDLOCK,HOLDLOCK) WHERE TargetId=@TargetId;
    IF @Action=''list''
    BEGIN
        SELECT ReleaseNo, Manifest, Signature, PublishUtc, Status, CAST(1 AS bit) AS Latest, CAST(NULL AS nvarchar(max)) AS Retained
        FROM dbo.CurrentRelease WHERE TargetId=@TargetId
        UNION ALL
        SELECT ReleaseNo, Manifest, Signature, PublishUtc, Status, CAST(0 AS bit), Retained
        FROM dbo.ArchivedRelease WHERE TargetId=@TargetId ORDER BY ReleaseNo DESC;
        RETURN;
    END;
    IF @Action=''read''
    BEGIN
        SELECT Package FROM dbo.CurrentRelease WHERE TargetId=@TargetId AND ReleaseNo=@ReleaseNo
        UNION ALL SELECT Package FROM dbo.ArchivedRelease WHERE TargetId=@TargetId AND ReleaseNo=@ReleaseNo;
        RETURN;
    END;
    IF @Action<>''prune'' OR @ReleaseNo IS NULL OR @Current IS NULL OR @ReleaseNo>=@Current
        OR (@Package IS NOT NULL AND (@Retained IS NULL OR DATALENGTH(@Package) NOT BETWEEN 1 AND 33554432))
    BEGIN
        RAISERROR(N''只能清理以前发布的文件版本。'',16,1);
        RETURN;
    END;
    IF @Package IS NULL
        DELETE dbo.ArchivedRelease WHERE TargetId=@TargetId AND ReleaseNo=@ReleaseNo;
    ELSE
        UPDATE dbo.ArchivedRelease SET Package=@Package, Retained=@Retained
        WHERE TargetId=@TargetId AND ReleaseNo=@ReleaseNo;
    IF @@ROWCOUNT<>1 RAISERROR(N''历史版本已变化，请刷新。'',16,1);
END;
');
GRANT EXECUTE ON dbo.usp_ManageFileHistory TO HOHUpdatePublisher;

/* ---------- 4. 版本记录 ---------- */

IF EXISTS (SELECT 1 FROM dbo.SchemaVersion)
    UPDATE dbo.SchemaVersion SET Version = 2, UpdatedUtc = SYSUTCDATETIME();
ELSE
    INSERT dbo.SchemaVersion(Version) VALUES (2);

COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    DECLARE @SetupError nvarchar(2048);
    SET @SetupError=ERROR_MESSAGE();
    RAISERROR(N'%s',16,1,@SetupError);
    RETURN;
END CATCH;
PRINT N'更新库初始化完成。请再用数据库管理员账号调用 usp_GrantTargetAccess 为终端和发布账号授权。';
