namespace SwLicenseWatcher.Core;

public static class ThirdPartyNotices
{
    public const string Text = """
        SW License Watcher 제3자 라이선스 고지

        이 소프트웨어는 아래 제3자 구성요소를 포함합니다. 각 구성요소의 저작권은 해당 작성자에게 있으며, 표기된 라이선스를 따릅니다.

        직원 PC 설치본
        - .NET Runtime 및 함께 게시되는 Microsoft.Extensions, System.Drawing.Common, System.ServiceProcess.ServiceController — MIT License. https://github.com/dotnet/runtime
        - BouncyCastle.Cryptography 2.7.0 — MIT License. https://www.bouncycastle.org/licence.html
        - Microsoft.Toolkit.Uwp.Notifications 7.1.3 — MIT License. https://github.com/CommunityToolkit/Windows

        관리 서버와 관리 화면
        - Microsoft.Data.SqlClient 8.0.0 — MIT License. https://github.com/dotnet/SqlClient
        - MySqlConnector 2.6.2 — MIT License. https://github.com/mysql-net/MySqlConnector
        - Npgsql 10.0.3 — PostgreSQL License. https://github.com/npgsql/npgsql
        - Microsoft.IdentityModel.JsonWebTokens 8.23.0, Microsoft.IdentityModel.Protocols.OpenIdConnect 8.23.0, Microsoft.IdentityModel.Tokens 8.23.0 — MIT License. https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet
        - Microsoft.AspNetCore.Components.WebAssembly 11.0.0 — MIT License. https://github.com/dotnet/aspnetcore

        MIT License

        Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

        The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

        THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

        PostgreSQL License

        Npgsql is covered by the PostgreSQL License. Permission to use, copy, modify, and distribute this software and its documentation for any purpose, without fee, and without a written agreement is hereby granted, provided that the copyright notice and this paragraph and the following two paragraphs appear in all copies.

        IN NO EVENT SHALL THE AUTHORS BE LIABLE TO ANY PARTY FOR DIRECT, INDIRECT, SPECIAL, INCIDENTAL, OR CONSEQUENTIAL DAMAGES, INCLUDING LOST PROFITS, ARISING OUT OF THE USE OF THIS SOFTWARE AND ITS DOCUMENTATION, EVEN IF THE AUTHORS HAVE BEEN ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

        THE AUTHORS SPECIFICALLY DISCLAIM ANY WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE. THE SOFTWARE PROVIDED HEREUNDER IS ON AN "AS IS" BASIS, AND THE AUTHORS HAVE NO OBLIGATIONS TO PROVIDE MAINTENANCE, SUPPORT, UPDATES, ENHANCEMENTS, OR MODIFICATIONS.
        """;
}
