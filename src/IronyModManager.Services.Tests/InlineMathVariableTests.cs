using System;
using IronyModManager.Shared.Configuration;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Readers;
using IronyModManager.IO.Mods;
using IronyModManager.IO.Mods.InfoProviders;
using IronyModManager.Parser;
using IronyModManager.Parser.Common.Args;
using IronyModManager.Parser.Common.Parsers;
using IronyModManager.Parser.Default;
using IronyModManager.Parser.Generic;
using IronyModManager.Shared;
using IronyModManager.Shared.Cache;
using IronyModManager.Shared.MessageBus;
using IronyModManager.Shared.Models;
using IronyModManager.Tests.Common;
using Moq;
using Xunit;
using Xunit.Abstractions;
using ValueType = IronyModManager.Shared.Models.ValueType;

namespace IronyModManager.Services.Tests
{
    public class InlineMathVariableTests(ITestOutputHelper output)
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Merge_preserves_inline_math_and_includes_its_file_local_variable(bool gui)
        {
            var source = gui ? """
                @w = 450
                @unused = 100
                guiTypes = {
                    containerWindowType = {
                        name = "t_entry"
                        size = {
                            width = @[ w - 20 ]
                            height = 79
                        }
                    }
                }
                """ : """
                @advanced_cost = 1000
                @unused = 100
                test_district = {
                    cost = {
                        minerals = @[ advanced_cost * 2 ]
                    }
                }
                """;
            var definitions = Parse(source, gui);
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            Assert.Equal(gui ? "t_entry" : "test_district", definition.Id);
            var expression = gui ? "@[ w - 20 ]" : "@[ advanced_cost * 2 ]";
            Assert.Contains(expression, definition.OriginalCode);
            Assert.Contains(expression, definition.Code);
            new MergeService().Merge(definitions);
            output.WriteLine(definition.Code);
            Assert.Contains(expression, definition.Code);
            var variable = Assert.Single(definition.Variables);
            Assert.Equal(gui ? "@w" : "@advanced_cost", variable.Id);
            Assert.Contains(gui ? "@w = 450" : "@advanced_cost = 1000", definition.Code);
            Assert.DoesNotContain("@unused", definition.Code);
            Assert.True(definition.Code.IndexOf(variable.Id, StringComparison.Ordinal) <
                definition.Code.IndexOf(gui ? "containerWindowType" : "test_district", StringComparison.Ordinal));
            if (gui)
            {
                Assert.StartsWith("guiTypes = {", definition.Code);
                Assert.Contains("    @w = 450", definition.Code);
            }

            await AssertExported(definition, gui, expression);
        }

        public static IEnumerable<object[]> ReferenceCases()
        {
            var cases = new (string Body, string[] Ids)[]
            {
                ("width = @width", ["@width"]),
                ("width = @[ width - 20 ]", ["@width"]),
                ("width = @[width-20]", ["@width"]),
                ("width = @[ width + width_extra / height ]", ["@width", "@width_extra", "@height"]),
                ("width = @[width_extra+width*height]", ["@width", "@width_extra", "@height"]),
                ("width = @[ width - 20 ] height = @[ height * 2 ]", ["@width", "@height"]),
                ("width = @[ width + width ] height = @width", ["@width"]),
                ("width = @[ width_extra - 20 ]", ["@width_extra"]),
                ("width = @[ -width * (height + 2) % 10 / 2 ]", ["@width", "@height"]),
                ("width = @[|width|]", ["@width"]),
                ("width = @[\twidth\n- 20 ]", ["@width"]),
                ("width = width height = width_extra", []),
                ("width = @[ 450 - 20 * (2 + 1) ]", []),
                ("width = @[ WIDTH - 20 ]", []),
                ("width = @[ not_width + width_extras ]", [])
            };
            foreach (var gui in new[] { true, false })
            {
                foreach (var item in cases)
                {
                    yield return [gui, item.Body, item.Ids];
                }
            }
        }

        [Theory]
        [MemberData(nameof(ReferenceCases))]
        public void Merge_collects_only_complete_references_and_preserves_declaration_order(bool gui, string body, string[] expectedIds)
        {
            var source = "@width = 450\n@width_extra = 50\n@height = 79\n@unused = 100\n" +
                (gui ? "guiTypes = { containerWindowType = { name = \"t_entry\" " + body + " } }" : "test_district = { " + body + " }");
            var definitions = Parse(source, gui);
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            var original = definition.OriginalCode;
            new MergeService().Merge(definitions);
            Assert.Equal(expectedIds, definition.Variables?.Select(d => d.Id).ToArray() ?? []);
            Assert.Equal(original, definition.OriginalCode);
            var previous = -1;
            foreach (var variable in definitions.Where(d => d.ValueType == ValueType.Variable))
            {
                var declaration = variable.OriginalCode.Trim();
                if (expectedIds.Contains(variable.Id))
                {
                    var index = definition.Code.IndexOf(declaration, StringComparison.Ordinal);
                    Assert.True(index > previous);
                    Assert.Equal(index, definition.Code.LastIndexOf(declaration, StringComparison.Ordinal));
                    previous = index;
                }
                else
                {
                    Assert.DoesNotContain(declaration, definition.Code);
                }
            }
            // The object body, including every math expression, is unchanged by assembly.
            var bodyLines = original.SplitOnNewLine();
            foreach (var line in bodyLines)
            {
                Assert.Contains(line.Trim(), definition.Code);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Merge_does_not_import_variables_from_another_file(bool gui)
        {
            var otherFile = Parse("@width = 900\n" + (gui ? "guiTypes = { containerWindowType = { name = \"other\" width = @width } }" :
                "other_district = { width = @width }"), gui);
            Assert.Contains(otherFile, d => d.Id == "@width");
            var definitions = Parse(gui ? "guiTypes = { containerWindowType = { name = \"t_entry\" width = @[ width - 20 ] } }" :
                "test_district = { width = @[ width - 20 ] }", gui);
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            new MergeService().Merge(definitions);
            Assert.True(definition.Variables == null || !definition.Variables.Any());
            Assert.DoesNotContain("@width =", definition.Code);
            Assert.Contains("@[ width - 20 ]", definition.Code);
        }

        [Fact]
        public void Nested_declaration_is_extracted_and_reattached_for_a_plain_reference()
        {
            var definitions = Parse("guiTypes = { containerWindowType = { name = \"t_entry\" @nested = 12 width = @nested } }", true);
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            Assert.DoesNotContain("@nested =", definition.OriginalCode);
            Assert.Contains(definitions, d => d.ValueType == ValueType.Variable && d.Id == "@nested");
            new MergeService().Merge(definitions);
            Assert.Equal("@nested", Assert.Single(definition.Variables).Id);
            Assert.Contains("@nested = 12", definition.Code);
            Assert.Contains("width = @nested", definition.Code);
        }

        public static IEnumerable<object[]> TransitiveCases()
        {
            var cases = new (string Declarations, string Reference, string[] Ids)[]
            {
                ("@b = 10\n@a = @[ b + 1 ]", "@a", ["@b", "@a"]),
                ("@b = 10\n@a = @b", "@a", ["@b", "@a"]),
                ("@b = 10\n@a = @[ b + 1 ]", "@[ a * 2 ]", ["@b", "@a"]),
                ("@c = 10\n@b = @[ c + 1 ]\n@a = @[ b + 1 ]", "@a", ["@c", "@b", "@a"]),
                ("@c = 10\n@b = @[ c + 1 ]\n@a = @[ c + b ]", "@a", ["@c", "@b", "@a"]),
                ("@width_extra = 5\n@width = 9\n@a = @[width_extra*2]", "@a", ["@width_extra", "@a"]),
                ("@width = 9\n@a = width", "@a", ["@a"]),
                ("@a = @[ 20 + 1 ]", "@a", ["@a"]),
                ("@a = @[ missing + 1 ]", "@a", ["@a"]),
                ("@a = @[ a + 1 ]", "@a", ["@a"]),
                ("@a = @[ b + 1 ]\n@b = @[ a + 1 ]", "@a", ["@a", "@b"]),
                ("@b = 10\n@a = @[ b + 1 ]\n@x = 20", "@x", ["@x"]),
                ("@b = 10\n@a = @[ b + b ]", "@[ a + a ]", ["@b", "@a"]),
                ("@b = 10\n@a = @[|b|]", "@a", ["@b", "@a"])
            };
            foreach (var gui in new[] { true, false })
            {
                foreach (var item in cases)
                {
                    yield return [gui, item.Declarations, item.Reference, item.Ids];
                }
            }
        }

        [Theory]
        [MemberData(nameof(TransitiveCases))]
        public void Merge_includes_transitive_dependencies_once_in_declaration_order(bool gui, string declarations, string reference, string[] expectedIds)
        {
            var source = declarations + "\n@unused = 100\n" + (gui ?
                "guiTypes = { containerWindowType = { name = \"t_entry\" width = " + reference + " } }" :
                "test_district = { width = " + reference + " }");
            var definitions = Parse(source, gui);
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            var original = definition.OriginalCode;
            new MergeService().Merge(definitions);
            Assert.Equal(expectedIds, definition.Variables?.Select(d => d.Id).ToArray() ?? []);
            Assert.Equal(original, definition.OriginalCode);
            Assert.Contains(reference, definition.Code);
            var previous = -1;
            foreach (var variable in definitions.Where(d => d.ValueType == ValueType.Variable))
            {
                var declaration = variable.OriginalCode.Trim();
                if (expectedIds.Contains(variable.Id))
                {
                    var index = definition.Code.IndexOf(declaration, StringComparison.Ordinal);
                    Assert.True(index > previous);
                    Assert.Equal(index, definition.Code.LastIndexOf(declaration, StringComparison.Ordinal));
                    previous = index;
                }
                else
                {
                    Assert.DoesNotContain(declaration, definition.Code);
                }
            }
        }

        [Fact]
        public void Merge_preserves_namespace_placement_with_math_dependencies()
        {
            var definitions = Parse("namespace = test\n@width = 450\ntest_district = { width = @[ width - 20 ] }", false);
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            new MergeService().Merge(definitions);
            var namespaceDefinition = Assert.Single(definitions, d => d.ValueType == ValueType.Namespace);
            Assert.Equal(new[] { namespaceDefinition.Id, "@width" }, definition.Variables.Select(d => d.Id));
            Assert.StartsWith("namespace = test" + Environment.NewLine + "@width = 450", definition.Code);
            Assert.Contains("@[ width - 20 ]", definition.Code);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Export_preserves_transitive_variables_and_expressions(bool gui)
        {
            var source = "@base_cost = 100\n@advanced_cost = @[ base_cost * 2 ]\n@unused = 999\n" + (gui ?
                "guiTypes = { containerWindowType = { name = \"t_entry\" width = @advanced_cost } }" :
                "test_district = { cost = @advanced_cost }");
            var definitions = Parse(source, gui);
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            new MergeService().Merge(definitions);
            Assert.Equal(new[] { "@base_cost", "@advanced_cost" }, definition.Variables.Select(d => d.Id));
            Assert.True(definition.Code.IndexOf("@base_cost = 100", StringComparison.Ordinal) <
                definition.Code.IndexOf("@advanced_cost =", StringComparison.Ordinal));
            await AssertExported(definition, gui, "@[ base_cost * 2 ]");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Merge_keeps_each_objects_dependency_closure_separate(bool gui)
        {
            var source = "@b = 10\n@a = @[ b + 1 ]\n@y = 20\n@x = @[ y + 1 ]\n" + (gui ?
                "guiTypes = { containerWindowType = { name = \"first\" width = @a } containerWindowType = { name = \"second\" width = @x } }" :
                "first = { width = @a } second = { width = @x }");
            var definitions = Parse(source, gui);
            new MergeService().Merge(definitions);
            var first = Assert.Single(definitions, d => d.Id == "first");
            var second = Assert.Single(definitions, d => d.Id == "second");
            Assert.Equal(new[] { "@b", "@a" }, first.Variables.Select(d => d.Id));
            Assert.Equal(new[] { "@y", "@x" }, second.Variables.Select(d => d.Id));
            Assert.Contains("@b = 10", first.Code);
            Assert.DoesNotContain("@y = 20", first.Code);
            Assert.Contains("@y = 20", second.Code);
            Assert.DoesNotContain("@b = 10", second.Code);
        }

        [Fact]
        public void Merge_follows_long_chains_without_recursive_calls()
        {
            var declarations = new[] { "@v0 = 10" }.Concat(Enumerable.Range(1, 255).Select(i => $"@v{i} = @[ v{i - 1} + 1 ]"));
            var definitions = Parse(string.Join(Environment.NewLine, declarations) + "\ntest_district = { width = @v255 }", false);
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            new MergeService().Merge(definitions);
            Assert.Equal(Enumerable.Range(0, 256).Select(i => $"@v{i}"), definition.Variables.Select(d => d.Id));
            Assert.StartsWith("@v0 = 10", definition.Code);
            Assert.Contains("@v255 = @[ v254 + 1 ]", definition.Code);
        }

        [Fact]
        public void Merge_uses_variable_code_when_original_code_is_unavailable()
        {
            var definitions = Parse("@b = 10\n@a = @[ b + 1 ]\ntest_district = { width = @a }", false);
            var variable = Assert.Single(definitions, d => d.Id == "@a");
            variable.OriginalCode = null;
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            new MergeService().Merge(definitions);
            Assert.Equal(new[] { "@b", "@a" }, definition.Variables.Select(d => d.Id));
            Assert.Contains("@b = 10", definition.Code);
            Assert.Contains("@a = @[ b + 1 ]", definition.Code);
        }

        [Theory]
        [InlineData("@factor = 0.6", "@[ factor * 100 ]", new[] { "@factor" })]
        [InlineData("@base = 0.3\n@factor = @[ base * 2 ]", "@[ factor * 100 ]", new[] { "@base", "@factor" })]
        [InlineData("@factor = 60", "@factor", new[] { "@factor" })]
        public void Inline_resolution_preserves_the_caller_and_its_variable_dependencies(string declarations, string reference, string[] expectedIds)
        {
            IronyModManager.Localization.CurrentLocale.SetCurrent(Shared.Constants.DefaultAppCulture);
            var definitions = Parse(declarations + "\ntest_decision = { inline_script = { script = \"qa_time\" time = " + reference + " } }", false);
            var caller = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            Assert.True(caller.ContainsInlineIdentifier);
            var merger = new MergeService();
            merger.Merge(definitions);
            Assert.Equal(expectedIds, caller.Variables.Select(d => d.Id));
            var resolver = new ParametrizedParser(new CodeParser(new Logger()));
            var expanded = resolver.ProcessOptimized("days = $time$", caller.Code, out _);
            var results = Parse(expanded, false);
            merger.Merge(results.Concat(caller.Variables));
            var resolved = Assert.Single(results, d => d.ValueType == ValueType.Object);
            Assert.Equal("test_decision", resolved.Id);
            Assert.Contains("days = " + reference, resolved.Code);
            foreach (var id in expectedIds)
            {
                Assert.Contains(id, resolved.Variables.Select(d => d.Id));
                Assert.Contains(id + " =", resolved.Code);
            }
        }

        [Fact]
        public void An_inline_hint_without_an_inline_script_still_assembles_variables()
        {
            var definitions = Parse("@width = 450\ntest_district = { width = @[ width - 20 ] }", false);
            var definition = Assert.Single(definitions, d => d.ValueType == ValueType.Object);
            definition.ContainsInlineIdentifier = true;
            new MergeService().Merge(definitions);
            Assert.Equal("@width", Assert.Single(definition.Variables).Id);
            Assert.Contains("@width = 450", definition.Code);
        }

        private async Task AssertExported(IDefinition definition, bool gui, string expression)
        {
            var directory = Path.Combine(Path.GetTempPath(), $"IronyInlineMathTests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                var exporter = new ModPatchExporter(new ObjectClone(), new Cache(), Mock.Of<IReader>(),
                    [new StellarisDefinitionInfoProvider()], Mock.Of<IMessageBus>(), Mock.Of<IDomainConfiguration>(c => c.GetOptions() == new DomainConfigurationOptions()));
                Assert.True(await exporter.ExportDefinitionAsync(new ModPatchExporterParameters
                {
                    Game = Shared.Constants.GamesTypes.Stellaris.Id,
                    RootPath = directory,
                    PatchPath = "patch",
                    Definitions = [definition]
                }));
                var file = Assert.Single(Directory.GetFiles(directory, gui ? "*.gui" : "*.txt", SearchOption.AllDirectories));
                var exported = await File.ReadAllTextAsync(file);
                Assert.Equal(definition.Code.TrimEnd(), exported.TrimEnd());
                foreach (var dependency in definition.Variables)
                {
                    Assert.Contains(dependency.OriginalCode.Trim(), exported);
                }
                Assert.Contains(expression, exported);
                Assert.DoesNotContain("@unused", exported);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        private List<IDefinition> Parse(string source, bool gui)
        {
            DISetup.SetupContainer();
            var args = new ParserArgs
            {
                File = gui ? "interface/test.gui" : "common/districts/test.txt",
                Lines = source.SplitOnNewLine(),
                ModName = "test",
                ContentSHA = "sha"
            };
            var codeParser = new CodeParser(new Logger());
            BaseParser parser = gui ? new GraphicsParser(new ObjectClone(), codeParser, null) : new DefaultParser(codeParser, null);
            var definitions = parser.Parse(args).ToList();
            Assert.DoesNotContain(definitions, d => d.ValueType == ValueType.Invalid);
            return definitions;
        }

        private sealed class MergeService() : ModBaseService(null, null, null, null, null, null, null, null)
        {
            public void Merge(IEnumerable<IDefinition> definitions) => MergeDefinitions(definitions);
        }
    }
}
