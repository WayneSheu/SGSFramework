using FluentAssertions;
using SGS.Modules.XXX1.Application.Features.Samples.Commands;
using SGS.Modules.XXX1.Application.Features.Samples.Dtos;
using SGS.Modules.XXX1.Infrastructure.Entities;
using System.ComponentModel.DataAnnotations;
using Xunit;

namespace SGS.Modules.XXX1.Tests
{
    public class SampleEntityTests
    {
        [Fact]
        public void Create_NormalizesCode_AndDefaultsToActive()
        {
            var entity = SampleEntity.Create("  ab-01 ", " 名稱 ", "  ");

            entity.Code.Should().Be("AB-01");
            entity.Name.Should().Be("名稱");
            entity.Description.Should().BeNull();
            entity.IsActive.Should().BeTrue();
            entity.IsDeleted.Should().BeFalse();
        }

        [Theory]
        [InlineData("", "name")]
        [InlineData("code", " ")]
        public void Create_RequiresCodeAndName(string code, string name)
        {
            var act = () => SampleEntity.Create(code, name, null);

            act.Should().Throw<ArgumentException>();
        }

        [Fact]
        public void UpdateDetails_ChangesFields_ButNotCode()
        {
            var entity = SampleEntity.Create("A1", "舊名稱", null);

            entity.UpdateDetails("新名稱", "說明", isActive: false);

            entity.Code.Should().Be("A1");
            entity.Name.Should().Be("新名稱");
            entity.Description.Should().Be("說明");
            entity.IsActive.Should().BeFalse();
        }

        [Fact]
        public void MarkDeleted_SetsSoftDeleteFields_AndBlocksFurtherUpdates()
        {
            var entity = SampleEntity.Create("A1", "名稱", null);
            var now = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

            entity.MarkDeleted("tester", now);

            entity.IsDeleted.Should().BeTrue();
            entity.DeletedBy.Should().Be("tester");
            entity.DeletedOnUtc.Should().Be(now);
            var act = () => entity.UpdateDetails("x", null, true);
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void MarkDeleted_IsIdempotent()
        {
            var entity = SampleEntity.Create("A1", "名稱", null);
            var first = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

            entity.MarkDeleted("first", first);
            entity.MarkDeleted("second", first.AddDays(1));

            entity.DeletedBy.Should().Be("first");
            entity.DeletedOnUtc.Should().Be(first);
        }
    }

    public class SampleValidationTests
    {
        private static IList<ValidationResult> Validate(object model)
        {
            var results = new List<ValidationResult>();
            Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
            return results;
        }

        [Fact]
        public void CreateCommand_Valid_PassesValidation()
        {
            Validate(new CreateSampleCommand { Code = "A1", Name = "名稱" }).Should().BeEmpty();
        }

        [Fact]
        public void CreateCommand_MissingCodeAndName_Fails()
        {
            Validate(new CreateSampleCommand()).Should().HaveCount(2);
        }

        [Fact]
        public void CreateCommand_TooLongCode_Fails()
        {
            Validate(new CreateSampleCommand { Code = new string('A', 21), Name = "名稱" })
                .Should().ContainSingle();
        }

        [Theory]
        [InlineData(0, 20)]
        [InlineData(1, 0)]
        [InlineData(1, 201)]
        public void SearchRequest_OutOfRangePaging_Fails(int pageIndex, int pageSize)
        {
            Validate(new SampleSearchRequest { PageIndex = pageIndex, PageSize = pageSize }).Should().NotBeEmpty();
        }

        [Fact]
        public void SearchRequest_Defaults_AreValid()
        {
            Validate(new SampleSearchRequest()).Should().BeEmpty();
        }
    }
}
