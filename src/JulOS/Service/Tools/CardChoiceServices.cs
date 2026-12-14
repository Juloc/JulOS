using Base.Core;
using Base.Data;
using Base.Service;

namespace JulOS.Tools;

// The person's switch for suggestion cards (decision 111, docs/TOOL-STATEMENTS.md section 10): "Confirm AI suggestion cards at once" in Settings, Personal, AI. Both services act on the caller's own setting and nothing else (DATA-03).

/// <summary>The caller's switch: on when it was never set.</summary>
[NoTool("a person's own switch is theirs on the page, never an AI's tool (TOOL-04)")]
public sealed class ReadCardChoice : Service<None, CardChoice>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<CardChoice>> Run(Call<None> c) =>
        new CardChoice(ToolCards.IsOn((await c.Sql.QueryAsync(ToolCards.EnabledSql, r => r.GetString(0), c.Ct, c.UserId, ToolCards.SettingKey)).FirstOrDefault()));
}

/// <summary>Saves the caller's own switch (the setting <see cref="ToolCards.SettingKey"/>, a row of the person). Nobody else's is ever touched.</summary>
[NoTool("a person's own switch is theirs on the page, never an AI's tool (TOOL-04)")]
public sealed class SaveCardChoice : Service<CardChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<CardChoice> c)
    {
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()",
            c.Ct, c.UserId, ToolCards.SettingKey, c.In.Enabled ? "true" : "false");
        return new None();
    }
}
