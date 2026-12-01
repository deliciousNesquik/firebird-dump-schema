-- The embedded-engine cross-check (README.md, "The cross-check"): the seed database and the database
-- the dumped script was applied to, compared inside the engine. isql is attached to the SEED; the
-- restored one is read through EXECUTE STATEMENT on an external data source, so both sides are read
-- by the same engine, with the same connection character set (-ch UTF8 on the applies, on this too):
--
--   isql -b -user SYSDBA -password masterkey -ch UTF8 'localhost/30550:livecheck' -i tools/live-check/cross-check.sql
--
-- Compared is every PSQL source the dump re-stores: the procedures' (top level), the functions', the
-- triggers' (RDB$TRIGGER_SOURCE whole, the engine's AS included), the views', the packages' headers
-- and bodies, and the database's own description. One line per object, ordered by kind and name. A
-- whole source does not fit what one EXECUTE STATEMENT may return (32 767 bytes) and the seed keeps
-- a 323 389-byte one, so the texts are compared 8000 characters at a time, length first — equal
-- lengths, then every chunk. A DIFF row carries the first 40 characters of both sides.
--
-- The known shape of the diffs is layout-only: a trigger declared `AS BEGIN END` on one line stores
-- "AS BEGIN END" and re-stores "AS\nBEGIN END", the AS and the body on their own lines as the dump
-- writes them (README, "What Firebird 5.0.3 refused": RDB$TRIGGER_SOURCE begins with its own AS).
-- Everything else re-stores byte-for-byte; the external trigger's source is NULL on both sides.
--
-- The restored database is the one the cross-check's own script built: livecheck_xcheck, the alias
-- of the private root's db/t24-crosscheck.fdb (README, "Root layout").

SET NAMES UTF8;

SET TERM ^ ;

EXECUTE BLOCK
RETURNS (LINE VARCHAR(500))
AS
    -- The database the AOT binary's script was applied to (the apply itself is the round-trip recipe
    -- of the README with the cross-check database in the target's place).
    DECLARE DSN VARCHAR(80) = 'localhost/30550:livecheck_xcheck';
    DECLARE KIND VARCHAR(20);
    DECLARE OBJ VARCHAR(80);
    DECLARE SAFE VARCHAR(100);
    DECLARE S BLOB SUB_TYPE TEXT;
    DECLARE TBL VARCHAR(30);
    DECLARE COL VARCHAR(40);
    DECLARE KEYCOL VARCHAR(40);
    DECLARE Q VARCHAR(600);
    DECLARE L_A INTEGER;
    DECLARE L_B INTEGER;
    DECLARE I INTEGER;
    DECLARE C_A VARCHAR(8000);
    DECLARE C_B VARCHAR(8000);
    DECLARE STATE VARCHAR(12);
    DECLARE H_A VARCHAR(60);
    DECLARE H_B VARCHAR(60);
BEGIN
    FOR SELECT 'database', 'live-check', rdb$description FROM rdb$database
        UNION ALL
        SELECT 'function', TRIM(rdb$function_name), rdb$function_source FROM rdb$functions
            WHERE COALESCE(rdb$system_flag, 0) = 0 AND rdb$package_name IS NULL
        UNION ALL
        SELECT 'package body', TRIM(rdb$package_name), rdb$package_body_source FROM rdb$packages
            WHERE COALESCE(rdb$system_flag, 0) = 0 AND rdb$package_body_source IS NOT NULL
        UNION ALL
        SELECT 'package header', TRIM(rdb$package_name), rdb$package_header_source FROM rdb$packages
            WHERE COALESCE(rdb$system_flag, 0) = 0
        UNION ALL
        SELECT 'procedure', TRIM(rdb$procedure_name), rdb$procedure_source FROM rdb$procedures
            WHERE COALESCE(rdb$system_flag, 0) = 0 AND rdb$package_name IS NULL
        UNION ALL
        SELECT 'trigger', TRIM(rdb$trigger_name), rdb$trigger_source FROM rdb$triggers
            WHERE COALESCE(rdb$system_flag, 0) = 0
        UNION ALL
        SELECT 'view', TRIM(rdb$relation_name), rdb$view_source FROM rdb$relations
            WHERE COALESCE(rdb$system_flag, 0) = 0 AND rdb$view_source IS NOT NULL
        ORDER BY 1, 2
        INTO :KIND, :OBJ, :S DO
    BEGIN
        -- The names are this seed's LC_ ones; doubled anyway, the comparison is a tool's, not the
        -- seed's, and a quote in a name must not end the statement early.
        SAFE = REPLACE(OBJ, '''', '''''');

        IF (KIND = 'database') THEN
        BEGIN
            TBL = 'rdb$database'; COL = 'rdb$description'; KEYCOL = NULL;
        END
        IF (KIND = 'function') THEN
        BEGIN
            TBL = 'rdb$functions'; COL = 'rdb$function_source'; KEYCOL = 'rdb$function_name';
        END
        IF (KIND = 'package body') THEN
        BEGIN
            TBL = 'rdb$packages'; COL = 'rdb$package_body_source'; KEYCOL = 'rdb$package_name';
        END
        IF (KIND = 'package header') THEN
        BEGIN
            TBL = 'rdb$packages'; COL = 'rdb$package_header_source'; KEYCOL = 'rdb$package_name';
        END
        IF (KIND = 'procedure') THEN
        BEGIN
            TBL = 'rdb$procedures'; COL = 'rdb$procedure_source'; KEYCOL = 'rdb$procedure_name';
        END
        IF (KIND = 'trigger') THEN
        BEGIN
            TBL = 'rdb$triggers'; COL = 'rdb$trigger_source'; KEYCOL = 'rdb$trigger_name';
        END
        IF (KIND = 'view') THEN
        BEGIN
            TBL = 'rdb$relations'; COL = 'rdb$view_source'; KEYCOL = 'rdb$relation_name';
        END

        -- The other side's length: NULL when it has no source there (or no row — neither can happen
        -- here, the catalogs being the same tables filled from the same statements).
        IF (KEYCOL IS NULL) THEN
            Q = 'SELECT CHAR_LENGTH(' || COL || ') FROM ' || TBL;
        ELSE
            Q = 'SELECT CHAR_LENGTH(' || COL || ') FROM ' || TBL || ' WHERE ' || KEYCOL || ' = ''' || SAFE || '''';
        EXECUTE STATEMENT :Q ON EXTERNAL DATA SOURCE :DSN AS USER 'SYSDBA' PASSWORD 'masterkey' INTO :L_B;
        L_A = CHAR_LENGTH(S);

        IF (S IS NULL AND L_B IS NULL) THEN
        BEGIN
            LINE = 'both null  ' || KIND || ' ' || OBJ;
            SUSPEND;
            CONTINUE;
        END

        STATE = 'DIFF';
        H_A = NULL; H_B = NULL;
        IF (S IS NOT NULL AND L_B IS NOT NULL AND L_A = L_B) THEN
        BEGIN
            STATE = 'IDENTICAL';
            I = 1;
            WHILE (I <= L_A AND STATE = 'IDENTICAL') DO
            BEGIN
                C_A = SUBSTRING(S FROM I FOR 8000);
                IF (KEYCOL IS NULL) THEN
                    Q = 'SELECT SUBSTRING(' || COL || ' FROM ' || I || ' FOR 8000) FROM ' || TBL;
                ELSE
                    Q = 'SELECT SUBSTRING(' || COL || ' FROM ' || I || ' FOR 8000) FROM ' || TBL
                        || ' WHERE ' || KEYCOL || ' = ''' || SAFE || '''';
                EXECUTE STATEMENT :Q ON EXTERNAL DATA SOURCE :DSN AS USER 'SYSDBA' PASSWORD 'masterkey' INTO :C_B;
                IF (C_A IS DISTINCT FROM C_B) THEN
                BEGIN
                    STATE = 'DIFF';
                    H_A = SUBSTRING(S FROM 1 FOR 40);
                    Q = 'SELECT SUBSTRING(' || COL || ' FROM 1 FOR 40) FROM ' || TBL;
                    IF (KEYCOL IS NOT NULL) THEN
                        Q = Q || ' WHERE ' || KEYCOL || ' = ''' || SAFE || '''';
                    EXECUTE STATEMENT :Q ON EXTERNAL DATA SOURCE :DSN AS USER 'SYSDBA' PASSWORD 'masterkey' INTO :H_B;
                END
                I = I + 8000;
            END
        END

        IF (STATE = 'DIFF') THEN
            LINE = 'DIFF       ' || KIND || ' ' || OBJ || '  len ' || L_A || ' vs ' || L_B
                || '  head a [' || H_A || '] head b [' || H_B || ']';
        ELSE
            LINE = STATE || ' ' || KIND || ' ' || OBJ;
        SUSPEND;
    END
END^

SET TERM ; ^
