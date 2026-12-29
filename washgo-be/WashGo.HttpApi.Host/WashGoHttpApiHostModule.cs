using WashGo.EntityFrameworkCore.WorkSignals;
using WashGo.HttpApi.Host.OpenApi;
using WashGo.HttpApi.Host.Endpoints;
using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Cors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Autofac;
using Volo.Abp.Data;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Modularity;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Swashbuckle;
using Volo.Abp.Threading;
using WashGo.Application;
using WashGo.Application.Features.AuthApplication.Services;
using WashGo.Application.Features.FileApplication.Services;
using WashGo.Core.Endpoint;
using WashGo.EntityFrameworkCore;
using WashGo.EntityFrameworkCore.EntityFrameworkCore;
using WashGo.EntityFrameworkCore.Seeding;
using WashGo.HttpApi;
using WashGo.HttpApi.Hubs;
using WashGo.HttpApi.Host.Workers;
using WashGo.Domain.Entities.Identity;
using Microsoft.AspNetCore.Authorization;
using WashGo.Domain.Shared.Validation;
using WashGo.HttpApi.Host;

namespace WashGo.HttpApi.Host
{
    [DependsOn(
        typeof(WashGoHttpApiModule),
        typeof(WashGoApplicationModule),
        typeof(WashGoEntityFrameworkCoreModule),
        typeof(AbpAutofacModule),
        typeof(AbpSwashbuckleModule)
    )]
    public class WashGoHttpApiHostModule : AbpModule
    {
        public override void ConfigureServices(ServiceConfigurationContext context)
        {
            var configuration = context.Services.GetConfiguration();

            // Background workers sleep until a commit signals new work (see WorkSignals) instead of polling Neon.
            context.Services.AddSingleton<BackgroundWorkSignals>();
            context.Services.AddSingleton<BackgroundWorkCommitInterceptor>();
            Configure<AbpDbContextOptions>(options =>
            {
                options.Configure(dbContext =>
                {
                    dbContext.UseNpgsql();
                    dbContext.DbContextOptions.AddInterceptors(dbContext.ServiceProvider.GetRequiredService<BackgroundWorkCommitInterceptor>());
                });
            });

            // JWT Authentication Configuration
            var secretKey = configuration["Jwt:SecretKey"];
            if (string.IsNullOrWhiteSpace(secretKey))
            {
                throw new AbpException("Jwt:SecretKey must be configured through application settings or environment variables.");
            }
            if (Encoding.UTF8.GetByteCount(secretKey) < 32)
            {
                throw new AbpException("Jwt:SecretKey must be at least 32 bytes (256 bits) for HMAC-SHA256.");
            }
            var issuer = configuration["Jwt:Issuer"] ?? "WashGoBackend";
            var audience = configuration["Jwt:Audience"] ?? "WashGoClients";

            context.Services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.RequireHttpsMetadata = false;
                options.SaveToken = true;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey)),
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero
                };
                options.Events = new JwtBearerEvents
                {
                    // Browsers cannot set headers on WebSocket requests, so the hub reads the token from the query string.
                    OnMessageReceived = messageContext =>
                    {
                        var accessToken = messageContext.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(accessToken) &&
                            messageContext.HttpContext.Request.Path.StartsWithSegments(NotificationHub.Path))
                            messageContext.Token = accessToken;
                        return Task.CompletedTask;
                    },
                    OnTokenValidated = async tokenContext =>
                    {
                        var userIdText = tokenContext.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                        var sessionIdText = tokenContext.Principal?.FindFirstValue("session_id");
                        if (!Guid.TryParse(userIdText, out var userId) ||
                            !Guid.TryParse(sessionIdText, out var sessionId))
                        {
                            AuthFailureResponses.Remember(tokenContext.HttpContext, AuthFailureResponses.InvalidToken, tokenContext.Principal);
                            tokenContext.Fail("Phiên đăng nhập không hợp lệ.");
                            return;
                        }

                        var tokenRepository = tokenContext.HttpContext.RequestServices
                            .GetRequiredService<IRepository<RefreshToken, Guid>>();
                        var userRepository = tokenContext.HttpContext.RequestServices
                            .GetRequiredService<IRepository<User, Guid>>();
                        var session = await tokenRepository.FindAsync(sessionId);
                        var user = await userRepository.FindAsync(userId);
                        if (AuthFailureResponses.Classify(userId, user, session, DateTime.UtcNow) is { } reason)
                        {
                            // A signed token of a locked/deleted account is trusted enough to tell its owner why.
                            var accessReason = reason is AuthFailureResponses.AccountLocked or AuthFailureResponses.AccountDeleted
                                ? await tokenContext.HttpContext.RequestServices.GetRequiredService<AccountAccessReasonReader>().ReasonAsync(user!)
                                : null;
                            AuthFailureResponses.Remember(tokenContext.HttpContext, reason, tokenContext.Principal, accessReason);
                            tokenContext.Fail("Phiên đăng nhập đã hết hiệu lực.");
                        }
                        else if (user!.RequiresPasswordChange)
                        {
                            PasswordChangeGate.Remember(tokenContext.HttpContext);
                        }
                    },
                    // 401/403 carry meta.code (AccountLocked, AccountDeleted, SessionRevoked, SessionExpired, TokenExpired, ...).
                    OnChallenge = AuthFailureResponses.WriteChallengeAsync,
                    OnForbidden = AuthFailureResponses.WriteForbiddenAsync
                };
            });

            context.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, AuditingAuthorizationResultHandler>();
            context.Services.AddAuthorization(options =>
            {
                options.AddPolicy("AdminOnly", policy => policy.RequireRole("Admin"));
                options.AddPolicy("MerchantOrAdmin", policy => policy.RequireRole("Admin", "Merchant"));
                options.AddPolicy("MerchantOnly", policy => policy.RequireRole("Merchant"));
                options.AddPolicy("ShipperOrAdmin", policy => policy.RequireRole("Admin", "Shipper"));
                options.AddPolicy("CustomerOnly", policy => policy.RequireRole("Customer"));
                options.AddPolicy("ShipperOnly", policy => policy.RequireRole("Shipper"));
                options.AddPolicy("OrderStatusUpdater", policy => policy.RequireRole("Admin", "Merchant", "Shipper"));
            });

            context.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.AddPolicy("payment-verification", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                            ?? httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 10, Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0, AutoReplenishment = true
                        }));
                options.AddPolicy("payment-result", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                            ?? httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 60, Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0, AutoReplenishment = true
                        }));
                options.AddPolicy("payment-return", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 30, Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0, AutoReplenishment = true
                        }));
                options.AddPolicy("public-catalog", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = Math.Clamp(configuration.GetValue("PublicCatalog:PermitLimit", 120), 1, 1000),
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0, AutoReplenishment = true
                        }));
                options.AddPolicy("auth-sensitive", httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            // Isolated regression logs in many seed users from one IP.
                            // Only Development may opt in; Staging/Production stay at 10/min.
                            PermitLimit = string.Equals(configuration["ASPNETCORE_ENVIRONMENT"], "Development", StringComparison.OrdinalIgnoreCase)
                                ? Math.Clamp(configuration.GetValue("Testing:AuthPermitLimit", 10), 10, 1000)
                                : 10,
                            Window = TimeSpan.FromMinutes(1),
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            QueueLimit = 0,
                            AutoReplenishment = true
                        }));
            });

            context.Services.Configure<ForwardedHeadersOptions>(options => ProxyHeaders.Configure(options, configuration));

            context.Services.AddCors(options =>
            {
                options.AddDefaultPolicy(builder =>
                {
                    builder
                        .WithOrigins(
                            configuration["App:CorsOrigins"]?
                                .Split(",", StringSplitOptions.RemoveEmptyEntries)
                                .Select(o => o.Trim())
                                .ToArray() ?? ["http://localhost:5173", "http://localhost:3000"]
                        )
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        .AllowCredentials();
                });
            });

            context.Services.AddSignalR();
            context.Services.AddHostedService<ReminderWorker>();
            context.Services.AddHostedService<PaymentVerificationWorker>();
            context.Services.AddHostedService<NotificationDeliveryWorker>();
            context.Services.AddHostedService<OrderChangeDeliveryWorker>();
            context.Services.AddHostedService<PrivateDocumentCleanupWorker>();
            context.Services.AddHostedService<ChatbotCleanupWorker>();
            context.Services.AddEndpointsApiExplorer();
            context.Services.AddSwaggerGen(options =>
            {
                options.SwaggerDoc("v1", new OpenApiInfo
                {
                    Title = "WashGo API - Hệ thống Giặt sấy & Tủ đồ thông minh",
                    Version = "v1",
                    Description = "RESTful & Minimal APIs cho hệ thống WashGo (DDD + Clean Architecture + ABP Framework)"
                });
                options.CustomSchemaIds(type => type.FullName);
                options.OperationFilter<UploadOperationFilter>();

                // Add JWT Security Definition for Swagger UI
                var securityScheme = new OpenApiSecurityScheme
                {
                    Name = "Authorization",
                    Description = "Nhập JWT Bearer token theo định dạng: Bearer {token}",
                    In = ParameterLocation.Header,
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    Reference = new OpenApiReference
                    {
                        Id = JwtBearerDefaults.AuthenticationScheme,
                        Type = ReferenceType.SecurityScheme
                    }
                };

                options.AddSecurityDefinition(JwtBearerDefaults.AuthenticationScheme, securityScheme);
                options.AddSecurityRequirement(new OpenApiSecurityRequirement
                {
                    { securityScheme, Array.Empty<string>() }
                });
            });
        }

        public override void OnApplicationInitialization(ApplicationInitializationContext context)
        {
            var app = context.GetApplicationBuilder();
            var env = context.GetEnvironment();
            var appConfiguration = context.ServiceProvider.GetRequiredService<IConfiguration>();

            // Must run first so every later middleware sees the client's IP and scheme.
            if (ProxyHeaders.Enabled(appConfiguration))
            {
                app.UseForwardedHeaders();
            }

            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
            }

            app.UseStaticFiles();
            // Uploaded evidence images live outside wwwroot so a Docker volume can persist them.
            var uploadRoot = UploadStorage.GetRoot(context.ServiceProvider.GetRequiredService<IConfiguration>());
            if (ObjectStorage.Provider(context.ServiceProvider.GetRequiredService<IConfiguration>()) == "Local")
            {
                Directory.CreateDirectory(uploadRoot);
                app.UseStaticFiles(new StaticFileOptions
                {
                    FileProvider = new PhysicalFileProvider(uploadRoot),
                    RequestPath = UploadStorage.RequestPath,
                    ServeUnknownFileTypes = false
                });
            }
            app.UseRouting();
            app.Use(async (http, next) =>
            {
                try { await next(http); }
                catch (CatalogRuleException ex) when (!http.Response.HasStarted)
                {
                    http.Response.StatusCode = 409;
                    await http.Response.WriteAsJsonAsync(new { succeeded = false, statusCode = 409, message = ex.Message, meta = new { code = ex.Code } });
                }
                catch (FinancialReportLimitException) when (!http.Response.HasStarted)
                {
                    http.Response.StatusCode = 413;
                    await http.Response.WriteAsJsonAsync(new { succeeded = false, statusCode = 413, message = "Báo cáo vượt giới hạn xử lý trực tiếp. Vui lòng thu hẹp khoảng ngày hoặc chọn một Merchant.", meta = new { code = "ReportTooLarge", maxRowsPerSource = FinancialReportLimitException.MaximumSourceRows } });
                }
                catch (StorageUnavailableException) when (!http.Response.HasStarted)
                {
                    http.Response.StatusCode = 503;
                    await http.Response.WriteAsJsonAsync(new { succeeded = false, statusCode = 503, message = "Dịch vụ lưu file tạm thời không khả dụng. Vui lòng thử lại sau.", meta = new { code = "StorageUnavailable" } });
                }
                catch (UploadAttachmentExpiredException) when (!http.Response.HasStarted)
                {
                    http.Response.StatusCode = 400;
                    await http.Response.WriteAsJsonAsync(new { succeeded = false, statusCode = 400, message = "Ảnh/video bản nháp đã hết hạn; vui lòng upload lại.", meta = new { code = "UploadExpired" } });
                }
            });
            app.UseCors();

            app.UseAuthentication();
            // Temporary-password accounts may only change the password, read their sessions or sign out.
            app.Use(PasswordChangeGate.InvokeAsync);
            app.UseRateLimiter();
            app.UseAuthorization();

            // The API explorer is for local development and CI; every deployed environment hides it unless enabled explicitly.
            if (appConfiguration.GetValue<bool?>("Swagger:Enabled") ?? env.IsDevelopment())
            {
                app.UseSwagger();
                app.UseSwaggerUI(options =>
                {
                    options.SwaggerEndpoint("/swagger/v1/swagger.json", "WashGo API v1");
                    options.RoutePrefix = "swagger";
                });
            }

            // Apply migrations everywhere; demo seeding defaults to Development only.
            using (var scope = context.ServiceProvider.CreateScope())
            {
                try
                {
                    var dbContext = scope.ServiceProvider.GetRequiredService<WashGoDbContext>();
                    dbContext.Database.Migrate();

                    var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
                    // Every environment (not only demo seeding) needs a terms version in force for /policy/current,
                    // /policy/customer and acknowledge. Only adds the baseline when none is in force; never edits a version.
                    if (configuration.GetValue("Terms:EnsureBaseline", true))
                        AsyncHelper.RunSync(() => scope.ServiceProvider.GetRequiredService<TermsPolicyBootstrap>().EnsureCurrentAsync());
                    if (configuration.GetValue("Seeding:Enabled", env.IsDevelopment()))
                    {
                        var seeder = scope.ServiceProvider.GetRequiredService<IDataSeeder>();
                        AsyncHelper.RunSync(() => seeder.SeedAsync());
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Startup] Migration/Seed notice: {ex.Message}");
                }
            }

            // Map all Minimal API endpoints implementing IEndpointBase
            app.UseEndpoints(endpoints =>
            {
                var handlers = context.ServiceProvider.GetServices<IEndpointBase>();
                // Every API endpoint goes through the rejection audit filter.
                var api = endpoints.MapGroup(string.Empty).AddEndpointFilter<AuditRejectionFilter>();
                foreach (var handler in handlers)
                {
                    handler.MapEndpoint(api);
                }
                HostedAssetEndpoints.Map(endpoints);
                endpoints.MapHub<NotificationHub>(NotificationHub.Path, options => options.CloseOnAuthenticationExpiration = true);
            });
        }
    }
}
