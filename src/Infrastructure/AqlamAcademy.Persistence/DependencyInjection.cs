using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AqlamAcademy.Application.Common.Interfaces;
using AqlamAcademy.Infrastructure.Persistence.Identity;
using AqlamAcademy.Infrastructure.Persistence.Services;
using AqlamAcademy.Infrastructure.Persistence.MultiTenancy;
using Finbuckle.MultiTenant.Abstractions;
using Microsoft.AspNetCore.DataProtection;

namespace AqlamAcademy.Infrastructure.Persistence;

public static class DependencyInjection
{
    public const string MigrationsAssembly = "AqlamAcademy.Migrators.PostgreSQL";

    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        // 1. Database
        var databaseSettings = configuration.GetSection(DatabaseSettings.SectionName).Get<DatabaseSettings>() 
            ?? throw new InvalidOperationException("Database settings are not configured.");

        // PostgreSQL only. Platform store (identity, organizations, lookups) always uses the shared database.
        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseNpgsql(
                databaseSettings.ConnectionString,
                x => x.MigrationsAssembly(MigrationsAssembly)));

        // Tenant store: shared database by default; a dedicated-tier tenant uses its own connection string.
        services.AddDbContext<TenantDbContext>((serviceProvider, options) =>
        {
            var tenant = serviceProvider.GetService<IMultiTenantContextAccessor<AqlamTenantInfo>>()?.MultiTenantContext?.TenantInfo;
            var connectionString = string.IsNullOrWhiteSpace(tenant?.ConnectionString)
                ? databaseSettings.ConnectionString
                : tenant.ConnectionString;

            options.UseNpgsql(
                connectionString,
                x => x.MigrationsAssembly(MigrationsAssembly)
                      .MigrationsHistoryTable(TenantDbContext.MigrationsHistoryTable));
        });

        services.Configure<CellSettings>(configuration.GetSection(CellSettings.SectionName));
        services.Configure<PlatformSettings>(configuration.GetSection(PlatformSettings.SectionName));

        // Data Protection keys in the platform database: encrypted values (e.g. dedicated-tier connection strings)
        // can be read by every API instance and survive redeployments.
        services.AddDataProtection()
            .SetApplicationName("AqlamAcademy")
            .PersistKeysToDbContext<ApplicationDbContext>();
        services.AddSingleton<ConnectionStringProtector>();
        services.AddScoped<TenantDatabaseMigrator>();

        // 2. ASP.NET Identity
        services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
        {
            options.Password.RequireDigit = false;
            options.Password.RequiredLength = 6;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireLowercase = false;
            options.User.RequireUniqueEmail = false;
        })
        .AddEntityFrameworkStores<ApplicationDbContext>()
        .AddDefaultTokenProviders();

        // 3. Application Services
        services.AddScoped<IIdentityService, IdentityService>();
        services.AddScoped<ApplicationDbInitializer>();
        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
        services.AddScoped<ITokenService, TokenService>();
        services.AddMemoryCache();
        services.AddScoped<ILookupService, LookupService>();
        services.AddScoped<ICourseService, CourseService>();
        services.AddScoped<IOrganizationPolicyReader, OrganizationPolicyReader>();
        services.Configure<Videos.VideoOptions>(configuration.GetSection(Videos.VideoOptions.SectionName));
        if (string.Equals(configuration[$"{Videos.VideoOptions.SectionName}:Provider"], Videos.VideoOptions.S3, StringComparison.OrdinalIgnoreCase))
            services.AddSingleton<AqlamAcademy.Application.Features.Teacher.Videos.IVideoStorage, Videos.S3VideoStorage>();
        else
        {
            services.AddSingleton<Videos.LocalVideoStorage>();
            services.AddSingleton<AqlamAcademy.Application.Features.Teacher.Videos.IVideoStorage>(sp => sp.GetRequiredService<Videos.LocalVideoStorage>());
        }
        services.AddScoped<Videos.VideoPlayback>();
        services.AddSingleton<Videos.HlsQueue>();
        services.AddSingleton<Videos.StreamTokens>();
        services.Configure<Videos.MediaWatchOptions>(configuration.GetSection(Videos.MediaWatchOptions.SectionName));
        services.AddSingleton<Videos.MediaWatch>();
        services.AddScoped<Videos.HlsTranscoder>();
        services.AddHostedService<Videos.HlsWorker>();
        services.AddScoped<AqlamAcademy.Application.Features.Teacher.Videos.IVideoLibrary, Videos.VideoLibrary>();
        services.AddScoped<LearnerAccess>();
        services.AddScoped<Learners>();
        services.AddScoped<ClassEnrollmentSync>();
        services.AddScoped<GradeReader>();
        services.AddScoped<AqlamAcademy.Application.Features.Academics.IAcademicYearService, AcademicYearService>();
        services.AddScoped<AqlamAcademy.Application.Features.Academics.IGradebookService, GradebookService>();
        services.AddScoped<AqlamAcademy.Application.Features.Academics.IReportCardService, ReportCardService>();
        services.AddScoped<AqlamAcademy.Application.Features.Communication.INotifier, Notifier>();
        services.Configure<Messaging.PushOptions>(configuration.GetSection(Messaging.PushOptions.SectionName));
        services.AddSingleton<Messaging.PushQueue>();
        services.AddHostedService<Messaging.PushDispatcher>();
        services.AddScoped<Messaging.IPushGateway, Messaging.WebPushGateway>();
        services.AddScoped<AqlamAcademy.Application.Features.Communication.IPushRegistry, Messaging.PushRegistry>();
        services.Configure<ChatOptions>(configuration.GetSection(ChatOptions.SectionName));
        services.AddScoped<ChatService>();
        services.AddScoped<UnreadChatMailer>();
        services.AddHostedService<UnreadChatMailerWorker>();
        services.AddScoped<AqlamAcademy.Application.Features.Communication.IChatSuggestionService, ChatSuggestionService>();
        services.AddScoped<AqlamAcademy.Application.Features.Communication.IChatService>(sp => sp.GetRequiredService<ChatService>());
        services.AddScoped<AqlamAcademy.Application.Features.Communication.IChatModerationService>(sp => sp.GetRequiredService<ChatService>());
        services.AddScoped<AqlamAcademy.Application.Features.Communication.INotificationInbox, NotificationInbox>();
        services.AddScoped<AqlamAcademy.Application.Features.Communication.IAnnouncementService, AnnouncementService>();
        services.AddScoped<AqlamAcademy.Application.Features.Attendance.IAttendanceService, AttendanceService>();
        services.AddScoped<AqlamAcademy.Application.Features.Parents.IParentService, ParentService>();
        services.AddScoped<AqlamAcademy.Application.Features.Organizations.Overview.IOrganizationOverviewService, OrganizationOverviewService>();
        services.AddScoped<AqlamAcademy.Application.Common.Interfaces.ICourseAccess, CourseAccess>();
        services.AddScoped<AqlamAcademy.Application.Features.Organizations.Settings.IOrganizationSettingsService, OrganizationSettingsService>();

        // Marketplace, payments and activation codes (Phase 5)
        services.AddSingleton(databaseSettings);
        services.AddScoped<TenantStores>();
        services.AddScoped<MarketplaceIndex>();
        services.AddScoped<AqlamAcademy.Application.Features.Marketplace.IMarketplaceReader, MarketplaceReader>();
        services.AddScoped<AqlamAcademy.Application.Features.Marketplace.IPublicProfileService, PublicProfileService>();
        services.AddScoped<AqlamAcademy.Application.Features.Marketplace.IPlatformMarketplaceService, PlatformMarketplaceService>();
        services.Configure<Payments.PaymentSettings>(configuration.GetSection(Payments.PaymentSettings.SectionName));
        services.AddSingleton<Payments.IPaymentProvider, Payments.TestPaymentProvider>();
        services.AddSingleton<Payments.PaymentProviders>();
        services.AddScoped<AqlamAcademy.Application.Features.Payments.IPaymentService, Payments.PaymentService>();
        services.AddScoped<AqlamAcademy.Application.Features.Payments.IEarningsService, Payments.EarningsService>();
        services.AddScoped<Payments.WalletService>();
        services.AddScoped<AqlamAcademy.Application.Features.Payments.IWalletService>(sp => sp.GetRequiredService<Payments.WalletService>());
        services.AddScoped<AqlamAcademy.Application.Features.Payments.IPayoutAdminService>(sp => sp.GetRequiredService<Payments.WalletService>());
        services.AddScoped<AqlamAcademy.Application.Features.Payments.IRefundService, Payments.RefundService>();
        services.AddScoped<AqlamAcademy.Application.Features.Teacher.Insights.IInsightsService, Services.InsightsService>();
        services.Configure<Ai.AiOptions>(configuration.GetSection(Ai.AiOptions.SectionName));
        services.AddSingleton<Ai.LocalTutorModel>();
        services.AddHttpClient<Ai.AnthropicTutorModel>();
        services.AddScoped<AqlamAcademy.Application.Features.Learning.IAiTutorService, Services.AiTutorService>();
        services.AddScoped<Payments.CodeHashKey>();
        services.AddScoped<AqlamAcademy.Application.Features.Payments.IActivationCodeService, Payments.ActivationCodeService>();

        // Email: queued and sent in the background; logged only when no SMTP host is configured.
        services.Configure<Messaging.EmailSettings>(configuration.GetSection(Messaging.EmailSettings.SectionName));
        services.AddSingleton<Messaging.EmailQueue>();
        services.AddHostedService<Messaging.EmailDispatcher>();
        if (string.IsNullOrWhiteSpace(configuration[$"{Messaging.EmailSettings.SectionName}:SmtpHost"]))
            services.AddSingleton<Messaging.IEmailSender, Messaging.LoggingEmailSender>();
        else
            services.AddSingleton<Messaging.IEmailSender, Messaging.SmtpEmailSender>();
        services.AddScoped<AqlamAcademy.Application.Features.Classes.IClassService, ClassService>();
        services.AddScoped<AqlamAcademy.Application.Features.Assessments.IAssessmentService, AssessmentService>();
        services.AddScoped<AqlamAcademy.Application.Features.Assessments.IAssignmentService, AssignmentService>();
        services.AddScoped<AqlamAcademy.Application.Features.Learning.ILearningService, LearningService>();
        services.AddScoped<IMembershipService, MembershipService>();
        services.AddScoped<PersonalOrganizationFactory>();
        services.AddScoped<IOrganizationAdminService, OrganizationAdminService>();
        services.AddScoped<IOrganizationMembersService, OrganizationMembersService>();
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<AqlamAcademy.Application.Features.Marketplace.IReviewService, ReviewService>();
        services.AddScoped<ILegalService, LegalService>();
        services.AddScoped<IPlatformAdminService, PlatformAdminService>();
        services.AddScoped<IPersonalDataService, PersonalDataService>();
        services.AddScoped<IPasswordRecoveryService, PasswordRecoveryService>();
        services.AddScoped<AqlamAcademy.Application.Features.Organizations.Members.IMemberImportService, MemberImportService>();
        services.Configure<JwtSettings>(configuration.GetSection(JwtSettings.SectionName));

        return services;
    }
}
