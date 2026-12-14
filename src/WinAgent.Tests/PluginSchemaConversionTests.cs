using System.Text.Json;
using NUnit.Framework;
using WinAgent.Core.Plugins;

namespace WinAgent.Tests
{
    /// <summary>
    /// DocumentPluginBridge.ConvertParametersSchema 回归（2026-10-24 用户实测
    /// "sql_set_editor 无法回写编辑器"根因：契约数组形 schema 被原样透传进
    /// FunctionDefinition.Parameters——LLM function schema 必须是对象形，非法 schema
    /// 被供应商忽略 → 模型以为工具无参、恒发 {}、缺参重试循环）。
    /// </summary>
    [TestFixture]
    public class PluginSchemaConversionTests
    {
        [Test]
        public void ArrayForm_ConvertedToObjectSchema_MatchingStaticShape()
        {
            var arr = "[{\"name\":\"sql\",\"type\":\"string\",\"description\":\"T-SQL batch\",\"required\":true},"
                    + "{\"name\":\"timeoutSeconds\",\"type\":\"integer\",\"description\":\"budget\",\"required\":false,\"default\":60}]";
            var r = DocumentPluginBridge.ConvertParametersSchema(arr) as object;
            var json = JsonSerializer.Serialize(r);
            var flat = json.Replace(" ", "");
            StringAssert.Contains("\"type\":\"object\"", json);
            StringAssert.Contains("\"sql\":{\"type\":\"string\",\"description\":\"T-SQL batch\"}", json);
            StringAssert.Contains("\"timeoutSeconds\":{\"type\":\"integer\"", flat);
            StringAssert.Contains("\"default\":60", flat);
            StringAssert.Contains("\"required\":[\"sql\"]", flat);
            StringAssert.Contains("\"additionalProperties\":false", flat);
            // 可选参数不得进 required
            StringAssert.DoesNotContain("\"required\":[\"sql\",\"timeoutSeconds\"]", flat);
        }

        [Test]
        public void ObjectForm_PassesThrough()
        {
            var obj = "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}},\"required\":[\"a\"]}";
            var r = DocumentPluginBridge.ConvertParametersSchema(obj);
            var json = JsonSerializer.Serialize(r);
            StringAssert.Contains("\"a\"", json);
            StringAssert.DoesNotContain("\"name\"", json);
        }

        [Test]
        public void BadShape_Throws()
        {
            Assert.Throws<JsonException>(() => DocumentPluginBridge.ConvertParametersSchema("\"just a string\""));
        }
    }
}
