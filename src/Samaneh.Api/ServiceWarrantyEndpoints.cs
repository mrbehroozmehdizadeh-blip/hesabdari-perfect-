using System.Security.Claims;
using Npgsql;

public static class ServiceWarrantyEndpoints
{
    public static void Map(WebApplication app)
    {
        var assets=app.MapGroup("/api/companies/{companyId:guid}/service/assets").RequireAuthorization();
        assets.MapGet("/",async Task<IResult>(Guid companyId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"WARRANTY_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT a.id,a.asset_tag,a.item_id,i.item_code,i.item_name,a.serial_id,s.serial_number,
                       a.owner_partner_id,p.display_name,a.contract_id,a.installed_at,a.warranty_starts_on,
                       a.warranty_ends_on,a.status,a.location_description
                  FROM service_registered_assets a
                  JOIN inventory_items i ON i.tenant_id=a.tenant_id AND i.company_id=a.company_id AND i.id=a.item_id
                  JOIN business_partners p ON p.tenant_id=a.tenant_id AND p.company_id=a.company_id AND p.id=a.owner_partner_id
                  LEFT JOIN inventory_serials s ON s.tenant_id=a.tenant_id AND s.company_id=a.company_id AND s.id=a.serial_id
                 WHERE a.tenant_id=@t AND a.company_id=@c ORDER BY a.registered_at DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),assetTag=r.GetString(1),itemId=r.GetGuid(2),itemCode=r.GetString(3),
                    itemName=r.GetString(4),serialId=r.IsDBNull(5)?(Guid?)null:r.GetGuid(5),serialNumber=r.IsDBNull(6)?null:r.GetString(6),
                    ownerPartnerId=r.GetGuid(7),ownerName=r.GetString(8),contractId=r.IsDBNull(9)?(Guid?)null:r.GetGuid(9),
                    installedAt=r.GetFieldValue<DateOnly>(10),warrantyStartsOn=r.GetFieldValue<DateOnly>(11),warrantyEndsOn=r.GetFieldValue<DateOnly>(12),
                    status=r.GetString(13),location=r.GetString(14)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        assets.MapPost("/",async Task<IResult>(Guid companyId,RegisterServiceAsset input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var tag=input.AssetTag?.Trim();var location=input.Location?.Trim()??"";var notes=input.Notes?.Trim()??"";
            if(string.IsNullOrWhiteSpace(tag)||tag.Length>60||location.Length>300||notes.Length>1500||
               input.WarrantyStartsOn<input.InstalledAt||input.WarrantyEndsOn<input.WarrantyStartsOn)
                return Results.BadRequest(new{error="مشخصات دارایی یا بازه ضمانت معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"WARRANTY_MANAGE",ct))return Results.Forbid();
            await using(var partner=new NpgsqlCommand("SELECT 1 FROM business_partners WHERE tenant_id=@t AND company_id=@c AND id=@p AND is_active AND partner_type IN('CUSTOMER','BOTH')",c,tx)){
                partner.Parameters.AddWithValue("t",tenant);partner.Parameters.AddWithValue("c",companyId);partner.Parameters.AddWithValue("p",input.OwnerPartnerId);
                if(await partner.ExecuteScalarAsync(ct)is null)return Results.ValidationProblem(new Dictionary<string,string[]>{{"ownerPartnerId",["مشتری فعال همین شرکت باید انتخاب شود."]}});
            }
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO service_registered_assets(id,tenant_id,company_id,asset_tag,item_id,serial_id,owner_partner_id,contract_id,
                      installed_at,warranty_starts_on,warranty_ends_on,location_description,notes,registered_by)
                    VALUES(@id,@t,@c,@tag,@item,@serial,@partner,@contract,@installed,@starts,@ends,@location,@notes,@actor)
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("tag",tag);cmd.Parameters.AddWithValue("item",input.ItemId);
                cmd.Parameters.AddWithValue("serial",(object?)input.SerialId??DBNull.Value);cmd.Parameters.AddWithValue("partner",input.OwnerPartnerId);
                cmd.Parameters.AddWithValue("contract",(object?)input.ContractId??DBNull.Value);cmd.Parameters.AddWithValue("installed",input.InstalledAt);
                cmd.Parameters.AddWithValue("starts",input.WarrantyStartsOn);cmd.Parameters.AddWithValue("ends",input.WarrantyEndsOn);
                cmd.Parameters.AddWithValue("location",location);cmd.Parameters.AddWithValue("notes",notes);cmd.Parameters.AddWithValue("actor",actor);
                await cmd.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شناسه دارایی یا شماره سریال قبلاً ثبت شده است."});}
             catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"references",["کالا، سریال، مشتری و قرارداد باید متعلق به همین شرکت باشند."]}});}
            await Audit(c,tx,tenant,companyId,actor,"SERVICE_ASSET_REGISTERED","SERVICE_ASSET",id,new{tag,itemId=input.ItemId,input.SerialId,input.OwnerPartnerId,input.WarrantyStartsOn,input.WarrantyEndsOn},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/service/assets/{id}",new{id,assetTag=tag});
        });

        var claims=app.MapGroup("/api/companies/{companyId:guid}/service/warranty-claims").RequireAuthorization();
        claims.MapGet("/",async Task<IResult>(Guid companyId,string? status,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var filter=Normalize(status);if(filter is not null&&!ClaimStates.Contains(filter))return Results.BadRequest(new{error="وضعیت ضمانت معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"WARRANTY_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT x.id,x.claim_number,x.asset_id,a.asset_tag,x.service_case_id,x.reported_at,x.failure_description,x.status,x.decision_note
                  FROM service_warranty_claims x JOIN service_registered_assets a
                    ON a.tenant_id=x.tenant_id AND a.company_id=x.company_id AND a.id=x.asset_id
                 WHERE x.tenant_id=@t AND x.company_id=@c AND (@status IS NULL OR x.status=@status)
                 ORDER BY x.created_at DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("status",(object?)filter??DBNull.Value);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),claimNumber=r.GetString(1),assetId=r.GetGuid(2),assetTag=r.GetString(3),
                    serviceCaseId=r.IsDBNull(4)?(Guid?)null:r.GetGuid(4),reportedAt=r.GetFieldValue<DateTimeOffset>(5),
                    failureDescription=r.GetString(6),status=r.GetString(7),decisionNote=r.GetString(8)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        claims.MapPost("/",async Task<IResult>(Guid companyId,CreateWarrantyClaim input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var number=input.ClaimNumber?.Trim();var failure=input.FailureDescription?.Trim();
            if(string.IsNullOrWhiteSpace(number)||number.Length>50||string.IsNullOrWhiteSpace(failure)||failure.Length>3000)
                return Results.BadRequest(new{error="شماره و شرح خرابی الزامی است."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"WARRANTY_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO service_warranty_claims(id,tenant_id,company_id,claim_number,asset_id,service_case_id,failure_description,created_by)
                    SELECT @id,@t,@c,@number,a.id,@case,@failure,@actor FROM service_registered_assets a
                     WHERE a.tenant_id=@t AND a.company_id=@c AND a.id=@asset AND a.status='ACTIVE'
                       AND current_date BETWEEN a.warranty_starts_on AND a.warranty_ends_on
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("number",number);cmd.Parameters.AddWithValue("asset",input.AssetId);
                cmd.Parameters.AddWithValue("case",(object?)input.ServiceCaseId??DBNull.Value);cmd.Parameters.AddWithValue("failure",failure);cmd.Parameters.AddWithValue("actor",actor);
                if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.Conflict(new{error="دارایی فعال با ضمانت معتبر برای این شرکت یافت نشد."});
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره پرونده ضمانت تکراری است."});}
             catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"references",["پرونده خدمات باید متعلق به همین شرکت باشد."]}});}
            await using(var h=new NpgsqlCommand("INSERT INTO service_warranty_claim_history(tenant_id,company_id,claim_id,from_status,to_status,note,changed_by) VALUES(@t,@c,@id,NULL,'SUBMITTED','ثبت اولیه درخواست ضمانت',@a)",c,tx)){
                h.Parameters.AddWithValue("t",tenant);h.Parameters.AddWithValue("c",companyId);h.Parameters.AddWithValue("id",id);h.Parameters.AddWithValue("a",actor);await h.ExecuteNonQueryAsync(ct);}
            await Audit(c,tx,tenant,companyId,actor,"WARRANTY_CLAIM_CREATED","WARRANTY_CLAIM",id,new{number,input.AssetId,input.ServiceCaseId},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/service/warranty-claims/{id}",new{id,claimNumber=number,status="SUBMITTED"});
        });

        var orders=app.MapGroup("/api/companies/{companyId:guid}/service/work-orders").RequireAuthorization();
        orders.MapGet("/",async Task<IResult>(Guid companyId,string? status,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var filter=Normalize(status);if(filter is not null&&!WorkStates.Contains(filter))return Results.BadRequest(new{error="وضعیت دستورکار معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SERVICE_WORK_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("""
                SELECT w.id,w.work_order_number,w.asset_id,a.asset_tag,w.partner_id,p.display_name,w.service_case_id,
                       w.warranty_claim_id,w.status,w.priority,w.assigned_to,w.scheduled_for,w.due_at,w.completed_at,
                       w.problem_summary,w.resolution_summary
                  FROM service_repair_work_orders w JOIN service_registered_assets a
                    ON a.tenant_id=w.tenant_id AND a.company_id=w.company_id AND a.id=w.asset_id
                  JOIN business_partners p ON p.tenant_id=w.tenant_id AND p.company_id=w.company_id AND p.id=w.partner_id
                 WHERE w.tenant_id=@t AND w.company_id=@c AND (@status IS NULL OR w.status=@status)
                 ORDER BY CASE w.priority WHEN 'URGENT' THEN 1 WHEN 'HIGH' THEN 2 WHEN 'NORMAL' THEN 3 ELSE 4 END,w.due_at NULLS LAST,w.created_at DESC LIMIT 500
                """,c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("status",(object?)filter??DBNull.Value);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))
                while(await r.ReadAsync(ct))rows.Add(new{id=r.GetGuid(0),number=r.GetString(1),assetId=r.GetGuid(2),assetTag=r.GetString(3),
                    partnerId=r.GetGuid(4),partnerName=r.GetString(5),serviceCaseId=r.IsDBNull(6)?(Guid?)null:r.GetGuid(6),
                    warrantyClaimId=r.IsDBNull(7)?(Guid?)null:r.GetGuid(7),status=r.GetString(8),priority=r.GetString(9),
                    assignedTo=r.IsDBNull(10)?(Guid?)null:r.GetGuid(10),scheduledFor=r.IsDBNull(11)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(11),
                    dueAt=r.IsDBNull(12)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(12),completedAt=r.IsDBNull(13)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(13),
                    problem=r.GetString(14),resolution=r.GetString(15)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
        orders.MapPost("/",async Task<IResult>(Guid companyId,CreateServiceWorkOrder input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var number=input.WorkOrderNumber?.Trim();var problem=input.ProblemSummary?.Trim();var priority=Normalize(input.Priority)??"NORMAL";
            if(string.IsNullOrWhiteSpace(number)||number.Length>50||string.IsNullOrWhiteSpace(problem)||problem.Length>2000||
               !Priorities.Contains(priority)||(input.ScheduledFor is not null&&input.DueAt is not null&&input.DueAt<input.ScheduledFor))
                return Results.BadRequest(new{error="اطلاعات دستورکار معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SERVICE_WORK_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO service_repair_work_orders(id,tenant_id,company_id,work_order_number,asset_id,partner_id,service_case_id,
                      warranty_claim_id,contract_id,priority,assigned_to,scheduled_for,due_at,problem_summary,created_by)
                    SELECT @id,@t,@c,@number,a.id,a.owner_partner_id,@case,@claim,a.contract_id,@priority,@assigned,@scheduled,@due,@problem,@actor
                      FROM service_registered_assets a
                     WHERE a.tenant_id=@t AND a.company_id=@c AND a.id=@asset AND a.status='ACTIVE'
                       AND (@claim IS NULL OR EXISTS(SELECT 1 FROM service_warranty_claims x WHERE x.tenant_id=@t AND x.company_id=@c
                         AND x.id=@claim AND x.asset_id=a.id AND x.status='APPROVED'))
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("number",number);cmd.Parameters.AddWithValue("asset",input.AssetId);
                cmd.Parameters.AddWithValue("case",(object?)input.ServiceCaseId??DBNull.Value);cmd.Parameters.AddWithValue("claim",(object?)input.WarrantyClaimId??DBNull.Value);
                cmd.Parameters.AddWithValue("priority",priority);cmd.Parameters.AddWithValue("assigned",(object?)input.AssignedTo??DBNull.Value);
                cmd.Parameters.AddWithValue("scheduled",(object?)input.ScheduledFor??DBNull.Value);cmd.Parameters.AddWithValue("due",(object?)input.DueAt??DBNull.Value);
                cmd.Parameters.AddWithValue("problem",problem);cmd.Parameters.AddWithValue("actor",actor);
                if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.Conflict(new{error="دارایی فعال یا ادعای ضمانت تأییدشده برای این دستورکار یافت نشد."});
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره دستورکار تکراری است."});}
             catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.ValidationProblem(new Dictionary<string,string[]>{{"references",["پرونده خدمات یا ادعای ضمانت باید متعلق به همین شرکت باشد."]}});}
            await using(var h=new NpgsqlCommand("INSERT INTO service_work_order_history(tenant_id,company_id,work_order_id,from_status,to_status,note,changed_by) VALUES(@t,@c,@id,NULL,'OPEN','ایجاد دستورکار',@a)",c,tx)){
                h.Parameters.AddWithValue("t",tenant);h.Parameters.AddWithValue("c",companyId);h.Parameters.AddWithValue("id",id);h.Parameters.AddWithValue("a",actor);await h.ExecuteNonQueryAsync(ct);}
            await Audit(c,tx,tenant,companyId,actor,"SERVICE_WORK_ORDER_CREATED","SERVICE_WORK_ORDER",id,new{number,input.AssetId,priority,input.WarrantyClaimId},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/service/work-orders/{id}",new{id,number,status="OPEN"});
        });
        orders.MapPost("/{workOrderId:guid}/transition",async Task<IResult>(Guid companyId,Guid workOrderId,TransitionServiceWorkOrder input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var next=Normalize(input.Status);var note=input.Note?.Trim()??"";
            if(next is null||!WorkStates.Contains(next)||note.Length>2000)return Results.BadRequest(new{error="وضعیت یا یادداشت معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SERVICE_WORK_MANAGE",ct))return Results.Forbid();
            string current;
            await using(var q=new NpgsqlCommand("SELECT status FROM service_repair_work_orders WHERE tenant_id=@t AND company_id=@c AND id=@id FOR UPDATE",c,tx)){
                q.Parameters.AddWithValue("t",tenant);q.Parameters.AddWithValue("c",companyId);q.Parameters.AddWithValue("id",workOrderId);
                var value=await q.ExecuteScalarAsync(ct);if(value is null)return Results.NotFound();current=(string)value;}
            try{
                await using var u=new NpgsqlCommand("UPDATE service_repair_work_orders SET status=@next,completed_at=CASE WHEN @next='COMPLETED' THEN now() ELSE NULL END,resolution_summary=CASE WHEN @next='COMPLETED' THEN @note ELSE resolution_summary END,updated_at=now() WHERE tenant_id=@t AND company_id=@c AND id=@id",c,tx);
                u.Parameters.AddWithValue("next",next);u.Parameters.AddWithValue("note",note);u.Parameters.AddWithValue("t",tenant);u.Parameters.AddWithValue("c",companyId);u.Parameters.AddWithValue("id",workOrderId);await u.ExecuteNonQueryAsync(ct);
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.RaiseException||ex.SqlState==PostgresErrorCodes.CheckViolation){return Results.Conflict(new{error="انتقال وضعیت دستورکار مجاز نیست."});}
            await using(var h=new NpgsqlCommand("INSERT INTO service_work_order_history(tenant_id,company_id,work_order_id,from_status,to_status,note,changed_by) VALUES(@t,@c,@id,@from,@to,@note,@a)",c,tx)){
                h.Parameters.AddWithValue("t",tenant);h.Parameters.AddWithValue("c",companyId);h.Parameters.AddWithValue("id",workOrderId);
                h.Parameters.AddWithValue("from",current);h.Parameters.AddWithValue("to",next);h.Parameters.AddWithValue("note",note);h.Parameters.AddWithValue("a",actor);await h.ExecuteNonQueryAsync(ct);}
            await Audit(c,tx,tenant,companyId,actor,"SERVICE_WORK_ORDER_STATUS_CHANGED","SERVICE_WORK_ORDER",workOrderId,new{from=current,to=next,note},ct);
            await tx.CommitAsync(ct);return Results.Ok(new{id=workOrderId,previousStatus=current,status=next});
        });
        orders.MapPost("/{workOrderId:guid}/parts",async Task<IResult>(Guid companyId,Guid workOrderId,RecordServicePart input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var note=input.Note?.Trim()??"";if(input.Quantity<=0||input.Quantity>1000000000||note.Length>500)return Results.BadRequest(new{error="مقدار یا توضیح قطعه معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SERVICE_WORK_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO service_work_order_parts(id,tenant_id,company_id,work_order_id,item_id,quantity,usage_note,recorded_by)
                    SELECT @id,@t,@c,w.id,@item,@quantity,@note,@actor FROM service_repair_work_orders w
                     JOIN inventory_items i ON i.tenant_id=w.tenant_id AND i.company_id=w.company_id AND i.id=@item AND i.is_active
                     WHERE w.tenant_id=@t AND w.company_id=@c AND w.id=@work AND w.status IN('IN_PROGRESS','WAITING_PARTS')
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("work",workOrderId);cmd.Parameters.AddWithValue("item",input.ItemId);
                cmd.Parameters.AddWithValue("quantity",input.Quantity);cmd.Parameters.AddWithValue("note",note);cmd.Parameters.AddWithValue("actor",actor);
                if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.Conflict(new{error="دستورکار در وضعیت مجاز یا کالای فعال این شرکت یافت نشد."});
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.CheckViolation||ex.SqlState==PostgresErrorCodes.ForeignKeyViolation){return Results.BadRequest(new{error="کالای مصرفی معتبر نیست."});}
            await Audit(c,tx,tenant,companyId,actor,"SERVICE_PART_RECORDED","SERVICE_WORK_ORDER",workOrderId,new{partId=id,input.ItemId,input.Quantity,inventoryPosting="NOT_POSTED"},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/service/work-orders/{workOrderId}/parts/{id}",new{id,input.ItemId,input.Quantity,inventoryMovementPosted=false});
        });
        orders.MapPost("/{workOrderId:guid}/visits",async Task<IResult>(Guid companyId,Guid workOrderId,RecordServiceVisit input,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            var note=input.Note?.Trim()??"";if(input.VisitNumber<=0||note.Length>2000)return Results.BadRequest(new{error="شماره بازدید یا یادداشت معتبر نیست."});
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SERVICE_WORK_MANAGE",ct))return Results.Forbid();
            var id=Guid.NewGuid();
            try{
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO service_field_visits(id,tenant_id,company_id,work_order_id,visit_number,planned_at,arrived_at,departed_at,technician_id,visit_note,created_by)
                    SELECT @id,@t,@c,w.id,@number,@planned,@arrived,@departed,@technician,@note,@actor
                      FROM service_repair_work_orders w WHERE w.tenant_id=@t AND w.company_id=@c AND w.id=@work AND w.status NOT IN('COMPLETED','CANCELLED')
                    """,c,tx);
                cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);
                cmd.Parameters.AddWithValue("work",workOrderId);cmd.Parameters.AddWithValue("number",input.VisitNumber);
                cmd.Parameters.AddWithValue("planned",input.PlannedAt);cmd.Parameters.AddWithValue("arrived",(object?)input.ArrivedAt??DBNull.Value);
                cmd.Parameters.AddWithValue("departed",(object?)input.DepartedAt??DBNull.Value);cmd.Parameters.AddWithValue("technician",input.TechnicianId);
                cmd.Parameters.AddWithValue("note",note);cmd.Parameters.AddWithValue("actor",actor);
                if(await cmd.ExecuteNonQueryAsync(ct)==0)return Results.Conflict(new{error="دستورکار باز برای ثبت بازدید یافت نشد."});
            }catch(PostgresException ex)when(ex.SqlState==PostgresErrorCodes.UniqueViolation){return Results.Conflict(new{error="شماره بازدید در این دستورکار تکراری است."});}
            await Audit(c,tx,tenant,companyId,actor,"SERVICE_FIELD_VISIT_RECORDED","SERVICE_WORK_ORDER",workOrderId,new{visitId=id,input.VisitNumber,input.TechnicianId,input.PlannedAt},ct);
            await tx.CommitAsync(ct);return Results.Created($"/api/companies/{companyId}/service/work-orders/{workOrderId}/visits/{id}",new{id,input.VisitNumber});
        });
        orders.MapGet("/{workOrderId:guid}/history",async Task<IResult>(Guid companyId,Guid workOrderId,ClaimsPrincipal user,NpgsqlDataSource? ds,CancellationToken ct)=>{
            if(!Identity(user,out var tenant,out var actor)||ds is null)return Results.Unauthorized();
            await using var c=await ds.OpenConnectionAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await SetTenant(c,tx,tenant,ct);
            if(!await AuthorizationQueries.HasPermission(c,tx,tenant,companyId,actor,"SERVICE_WORK_READ",ct))return Results.Forbid();
            await using var cmd=new NpgsqlCommand("SELECT from_status,to_status,note,changed_by,changed_at FROM service_work_order_history WHERE tenant_id=@t AND company_id=@c AND work_order_id=@id ORDER BY changed_at,id",c,tx);
            cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",companyId);cmd.Parameters.AddWithValue("id",workOrderId);
            var rows=new List<object>();await using(var r=await cmd.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))rows.Add(new{
                fromStatus=r.IsDBNull(0)?null:r.GetString(0),toStatus=r.GetString(1),note=r.GetString(2),changedBy=r.GetGuid(3),changedAt=r.GetFieldValue<DateTimeOffset>(4)});
            await tx.CommitAsync(ct);return Results.Ok(rows);
        });
    }

    private static readonly string[] ClaimStates=["SUBMITTED","UNDER_REVIEW","APPROVED","REJECTED","FULFILLED","CANCELLED"];
    private static readonly string[] WorkStates=["OPEN","ASSIGNED","IN_PROGRESS","WAITING_PARTS","COMPLETED","CANCELLED"];
    private static readonly string[] Priorities=["LOW","NORMAL","HIGH","URGENT"];
    private static string? Normalize(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim().ToUpperInvariant();
    private static bool Identity(ClaimsPrincipal p,out Guid tenant,out Guid actor){tenant=Guid.Empty;actor=Guid.Empty;return Guid.TryParse(p.FindFirst("tenant_id")?.Value,out tenant)&&Guid.TryParse(p.FindFirst("sub")?.Value??p.FindFirst(ClaimTypes.NameIdentifier)?.Value,out actor);}
    private static async Task SetTenant(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,CancellationToken ct){await using var cmd=new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)",c,tx);cmd.Parameters.AddWithValue("tenant",tenant.ToString());await cmd.ExecuteNonQueryAsync(ct);}
    private static async Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid tenant,Guid company,Guid actor,string type,string entity,Guid id,object payload,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("INSERT INTO audit_events(tenant_id,company_id,actor_id,event_type,entity_type,entity_id,payload) VALUES(@t,@c,@a,@type,@entity,@id,@payload::jsonb)",c,tx);
        cmd.Parameters.AddWithValue("t",tenant);cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("a",actor);
        cmd.Parameters.AddWithValue("type",type);cmd.Parameters.AddWithValue("entity",entity);cmd.Parameters.AddWithValue("id",id);
        cmd.Parameters.AddWithValue("payload",System.Text.Json.JsonSerializer.Serialize(payload));await cmd.ExecuteNonQueryAsync(ct);
    }
}
public sealed record RegisterServiceAsset(string? AssetTag,Guid ItemId,Guid? SerialId,Guid OwnerPartnerId,Guid? ContractId,DateOnly InstalledAt,DateOnly WarrantyStartsOn,DateOnly WarrantyEndsOn,string? Location,string? Notes);
public sealed record CreateWarrantyClaim(string? ClaimNumber,Guid AssetId,Guid? ServiceCaseId,string? FailureDescription);
public sealed record CreateServiceWorkOrder(string? WorkOrderNumber,Guid AssetId,Guid? ServiceCaseId,Guid? WarrantyClaimId,string? Priority,Guid? AssignedTo,DateTimeOffset? ScheduledFor,DateTimeOffset? DueAt,string? ProblemSummary);
public sealed record TransitionServiceWorkOrder(string? Status,string? Note);
public sealed record RecordServicePart(Guid ItemId,decimal Quantity,string? Note);
public sealed record RecordServiceVisit(int VisitNumber,DateTimeOffset PlannedAt,DateTimeOffset? ArrivedAt,DateTimeOffset? DepartedAt,Guid TechnicianId,string? Note);
