using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

var secret = Environment.GetEnvironmentVariable("JWT_SECRET");
if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32)
{
    Console.Error.WriteLine("ERROR: Set JWT_SECRET environment variable (at least 32 characters) before generating tokens.");
    Environment.Exit(1);
}

var role = GetArg(args, "--role") ?? "User";
var sub = GetArg(args, "--sub") ?? (role.Equals("Admin", StringComparison.OrdinalIgnoreCase) ? "admin-049" : "student-049");
var issuer = GetArg(args, "--issuer") ?? (Environment.GetEnvironmentVariable("JWT_ISSUER") ?? "scm-50-auth");
var audience = GetArg(args, "--audience") ?? (Environment.GetEnvironmentVariable("JWT_AUDIENCE") ?? "scm-50-api");
var isExpired = args.Contains("--expired");

var now = DateTime.UtcNow;
var notBefore = isExpired ? now.AddHours(-2) : now.AddMinutes(-1);
var expires = isExpired ? now.AddHours(-1) : now.AddHours(2);

var claims = new[]
{
    new Claim(JwtRegisteredClaimNames.Sub, sub),
    new Claim("role", role),
    new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
};

var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

var token = new JwtSecurityToken(
    issuer: issuer,
    audience: audience,
    claims: claims,
    notBefore: notBefore,
    expires: expires,
    signingCredentials: creds
);

Console.Write(new JwtSecurityTokenHandler().WriteToken(token));

static string? GetArg(string[] args, string key)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (args[i].Equals(key, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }
    return null;
}
