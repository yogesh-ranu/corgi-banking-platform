using Neobank.Data;
using Neobank.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddNeobankData(builder.Configuration.GetConnectionString("Neobank"));
builder.Services.AddSingleton<IBankClient, FakeBankClient>();
builder.Services.AddHostedService<OutboxDispatcher>();
builder.Services.AddHostedService<PaymentStatusPoller>();
builder.Services.AddHostedService<HoldExpiryJob>();
builder.Services.AddHostedService<CardSettlementJob>();
builder.Services.AddHostedService<IncomingTransferClearJob>();
builder.Services.AddHostedService<LedgerMonitor>();
builder.Build().Run();
