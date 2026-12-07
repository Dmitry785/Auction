using Application;
using Application.Common;
using Application.Interfaces;
using Application.Logic.User;
using Application.Services;
using Domain.Models;
using Infrastructure;
using Infrastructure.Services;
using MediatR;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Parbad.Builder;
using Parbad.Gateway.ParbadVirtual;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;

namespace Auction
{
    public class Program
    {
        public static void Main(string[] args)
        {
            JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Clear();

            var builder = WebApplication.CreateBuilder(args);
            var jwtSection = builder.Configuration.GetSection("JwtSettings");


            builder.Services.AddControllersWithViews();
            builder.Services.AddInfastructureLayer(builder.Configuration);

            builder.Services.AddApplicationLayer();

            builder.Services.AddTransient<LoginService>();
            builder.Services.AddTransient<DefaultDataHelper>();
            builder.Services.AddTransient<LotsManagementAndPaymentService>();
            builder.Services.AddScoped<CmdService>();
            builder.Services.AddHostedService<CmdListenerService>();
            builder.Services.AddSingleton<BanService>();
            builder.Services.AddTransient(p=>new DataServerApiService(StaticAttributes.DataServerHostName));
            builder.Services.AddSwaggerGen();

            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Limits.MaxConcurrentConnections = 100;
                options.Limits.MaxConcurrentUpgradedConnections = 100;
            });

            builder.Services.AddRateLimiter(options =>
            {
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(
                    context => RateLimitPartition.GetSlidingWindowLimiter(
                        context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown",
                        _ => new SlidingWindowRateLimiterOptions
                        {
                            PermitLimit = 120,
                            Window = TimeSpan.FromSeconds(60),
                            SegmentsPerWindow = 6
                        }));
                options.AddFixedWindowLimiter(StaticAttributes.AuthRateLimitName, options =>
                {
                    options.PermitLimit = 3;
                    options.Window = TimeSpan.FromSeconds(15);
                });
            });
            builder.Services.AddAuthentication(options =>{
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwtSection["Issuer"]!.ToString(),
                    ValidAudience = jwtSection["Audience"]!.ToString(),
                    IssuerSigningKey = new SymmetricSecurityKey(
                        Encoding.UTF8.GetBytes(jwtSection["SecretKey"]!.ToString())),
                    ClockSkew = TimeSpan.Zero
                };

                options.Events = new JwtBearerEvents()
                {
                    OnMessageReceived = context =>
                    {
                        context.Token = context.Request.Cookies[StaticAttributes.JwtAccessTokenName];
                        return Task.CompletedTask;
                    },
                    OnChallenge = async context =>
                    {
                        if (context.Handled) return;
                        context.HandleResponse();
                        await Console.Out.WriteLineAsync(context.HttpContext.Request.Path + context.HttpContext.Request.QueryString);
                        context.Response.Redirect(QueryHelpers.AddQueryString("/authorization/refresh", 
                            "returnUrl", context.HttpContext.Request.Path+context.HttpContext.Request.QueryString));
                    }
                };
            });
            builder.Services.AddAuthorization(opts =>
            {
                opts.AddPolicy(StaticAttributes.HasLinkedAccountPolicyName, p =>
                {
                    p.RequireClaim(StaticAttributes.HasLinkedAccountPolicyClaim);
                });
            }); 
            builder.Services.AddHttpContextAccessor();

            builder.Services.AddParbad()
                .ConfigureGateways(gateways =>
                {
                    gateways.AddParbadVirtual().WithOptions(options => options.GatewayPath = "/virtual-payment");
                })
                .ConfigureStorage(storage =>
                {
                    storage.UseMemoryCache();
                });

            builder.Services.AddMemoryCache();

            var app = builder.Build();

            //app.UseMiddleware<DdosProtectionMiddleware>();

            app.UseParbadVirtualGateway();

            app.Use(async (c, next) =>
            {
                Console.WriteLine($"{c.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown"} >> {c.Request.Path}");
                if (c.Request.Headers.ContainsKey("X-Forwarded-For"))
                {
                    //await c.Response.WriteAsync("Please, do not use X-Forwarded-For header");
                }
                await next.Invoke();
            });

            app.UseSwagger();
            app.UseSwaggerUI();

            app.UseRouting();
            app.UseStatusCodePages(async context =>
            {
                var response = context.HttpContext.Response;
                if (response.StatusCode == StatusCodes.Status403Forbidden)
                {
                    response.Redirect("/unauthorized");
                }
            });

            app.UseAuthentication();
            app.UseAuthorization();

            app.UseRateLimiter();

            app.MapControllers();

            app.UseStaticFiles();

            app.Run();
        }
    }
}

