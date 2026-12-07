using System;
using System.Linq;
using NJsonSchema;
using NJsonSchema.CodeGeneration;

namespace ExchangeBL
{
    /// <summary>Manages the generated types and converts JSON types to TSql types. </summary>
    public class TSqlTypeResolver : TypeResolverBase
    {
        /// <summary>Initializes a new instance of the <see cref="TSqlTypeResolver"/> class.</summary>
        /// <param name="settings">The generator settings.</param>
        public TSqlTypeResolver(TSqlGeneratorSettings settings)
            : this(settings, null)
        {
        }

        /// <summary>Initializes a new instance of the <see cref="TSqlTypeResolver"/> class.</summary>
        /// <param name="settings">The generator settings.</param>
        /// <param name="exceptionSchema">The exception type schema.</param>
        public TSqlTypeResolver(TSqlGeneratorSettings settings, JsonSchema exceptionSchema)
            : base(settings)
        {
            Settings = settings;
            ExceptionSchema = exceptionSchema;
        }

        /// <summary>Gets the exception schema.</summary>
        public JsonSchema ExceptionSchema { get; }

        /// <summary>Gets the generator settings.</summary>
        public TSqlGeneratorSettings Settings { get; }

        /// <summary>Resolves and possibly generates the specified schema.</summary>
        /// <param name="schema">The schema.</param>
        /// <param name="isNullable">Specifies whether the given type usage is nullable.</param>
        /// <param name="typeNameHint">The type name hint to use when generating the type and the type name is missing.</param>
        /// <returns>The type name.</returns>
        public override string Resolve(JsonSchema schema, bool isNullable, string typeNameHint)
        {
            return Resolve(schema, isNullable, typeNameHint, true);
        }

        /// <summary>Resolves and possibly generates the specified schema.</summary>
        /// <param name="schema">The schema.</param>
        /// <param name="isNullable">Specifies whether the given type usage is nullable.</param>
        /// <param name="typeNameHint">The type name hint to use when generating the type and the type name is missing.</param>
        /// <param name="checkForExistingSchema">Checks whether a named schema is already registered.</param>
        /// <returns>The type name.</returns>
        public string Resolve(JsonSchema schema, bool isNullable, string typeNameHint, bool checkForExistingSchema)
        {
            if (schema == null)
            {
                throw new ArgumentNullException(nameof(schema));
            }

            schema = GetResolvableSchema(schema);

            if (schema == ExceptionSchema)
            {
                return "System.Exception";
            }

            if (schema.Format == TSqlJsonFormatStrings.Max)
            {
                return Settings.LongStringType;
            }
            else
            {
                // Primitive schemas (no new type)
                if (Settings.GenerateOptionalPropertiesAsNullable &&
                schema is JsonSchemaProperty property &&
                !property.IsRequired)
                {
                    isNullable = true;
                }

                var markAsNullableType = Settings.GenerateNullableReferenceTypes && isNullable;


                if (schema.ActualTypeSchema.IsAnyType &&
                    schema.ActualDiscriminator == null &&
                    schema.InheritedSchema == null && // not in inheritance hierarchy
                    schema.AllOf.Count == 0 &&
                    !Types.ContainsKey(schema) &&
                    !schema.HasReference)
                {

                    string toReturn = markAsNullableType ? Settings.AnyType + "" : Settings.AnyType;

                    return toReturn;
                }


                var type = schema.ActualTypeSchema.Type;
                if (type == JsonObjectType.None && schema.ActualTypeSchema.IsEnumeration)
                {
                    type = schema.ActualTypeSchema.Enumeration.All(v => v is int) ?
                        JsonObjectType.Integer :
                        JsonObjectType.String;
                }

                if (type.IsNumber())
                {
                    return ResolveNumber(schema.ActualTypeSchema, isNullable);
                }

                if (type.IsInteger() && !schema.ActualTypeSchema.IsEnumeration)
                {
                    return ResolveInteger(schema.ActualTypeSchema, isNullable, typeNameHint);
                }

                if (type.IsBoolean())
                {
                    return ResolveBoolean(isNullable);
                }


                var nullableReferenceType = markAsNullableType ? "" : string.Empty;

                if (schema.IsBinary)
                {
                    return "byte[]" + nullableReferenceType;
                }

                if (type.IsString() && !schema.ActualTypeSchema.IsEnumeration)
                {
                    return ResolveString(schema.ActualTypeSchema, isNullable, typeNameHint);
                }

                // Type generating schemas

                if (schema.Type.IsArray())
                {
                    return ResolveArrayOrTuple(schema) + nullableReferenceType;
                }

                if (schema.IsDictionary)
                {
                    return ResolveDictionary(schema) + nullableReferenceType;
                }

                if (schema.ActualTypeSchema.IsEnumeration)
                {
                    return GetOrGenerateTypeName(schema, typeNameHint) + (isNullable ? "" : string.Empty);
                }

                if (schema.Type.IsNone() && type.IsObject())
                {
                    string toReturn = Settings.AnyType;

                    return toReturn;
                }

                return GetOrGenerateTypeName(schema, typeNameHint) + nullableReferenceType;
            }
        }

        /// <summary>Checks whether the given schema should generate a type.</summary>
        /// <param name="schema">The schema.</param>
        /// <returns>True if the schema should generate a type.</returns>
        protected override bool IsDefinitionTypeSchema(JsonSchema schema)
        {
            if ((schema.IsDictionary && !Settings.InlineNamedDictionaries) ||
                (schema.IsArray && !Settings.InlineNamedArrays) ||
                (schema.IsTuple && !Settings.InlineNamedTuples))
            {
                return true;
            }

            return base.IsDefinitionTypeSchema(schema);
        }

        private string ResolveString(JsonSchema schema, bool isNullable, string typeNameHint)
        {
            if (schema.Format == JsonFormatStrings.Date)
            {
                return isNullable && Settings.DateType?.ToLowerInvariant() != "string" ? Settings.DateType + "" : Settings.DateType;
            }

            if (schema.Format == JsonFormatStrings.DateTime)
            {
                return isNullable && Settings.DateTimeType?.ToLowerInvariant() != "string" ? Settings.DateTimeType + "" : Settings.DateTimeType;
            }

            if (schema.Format == JsonFormatStrings.Time)
            {
                return isNullable && Settings.TimeType?.ToLowerInvariant() != "string" ? Settings.TimeType + "" : Settings.TimeType;
            }

            if (schema.Format is JsonFormatStrings.Duration or JsonFormatStrings.TimeSpan)
            {
                return isNullable && Settings.TimeSpanType?.ToLowerInvariant() != "string" ? Settings.TimeSpanType + "" : Settings.TimeSpanType;
            }

            if (schema.Format == JsonFormatStrings.Byte)
            {
                return isNullable && Settings.ByteType?.ToLowerInvariant() != "string" ? Settings.ByteType + "" : Settings.ByteType;
            }

            if (schema.Format == JsonFormatStrings.Decimal)
            {
                return isNullable && Settings.DecimalType?.ToLowerInvariant() != "string" ? Settings.DecimalType + "" : Settings.DecimalType;
            }

            if (schema.Format == JsonFormatStrings.Double)
            {
                return isNullable && Settings.DoubleType?.ToLowerInvariant() != "string" ? Settings.DoubleType + "" : Settings.DoubleType;
            }

            if (schema.Format == JsonFormatStrings.Float)
            {
                return isNullable && Settings.FloatType?.ToLowerInvariant() != "string" ? Settings.FloatType + "" : Settings.FloatType;
            }

            if (schema.Format == JsonFormatStrings.Guid)
            {
                return isNullable && Settings.GuidType?.ToLowerInvariant() != "string" ? Settings.GuidType + "" : Settings.GuidType;
            }

            if (schema.Format == JsonFormatStrings.Long)
            {
                return isNullable && Settings.LongType?.ToLowerInvariant() != "string" ? Settings.LongType + "" : Settings.LongType;
            }

            var nullableReferenceType = Settings.GenerateNullableReferenceTypes && isNullable ? "null" : "not null";

            if (schema.Format == JsonFormatStrings.Uri)
            {
                return "System.Uri" + nullableReferenceType;
            }

#pragma warning disable 618 // used to resolve type from schemas generated with previous version of the library

            if (schema.Format == JsonFormatStrings.Guid || schema.Format == JsonFormatStrings.Uuid)
            {
                return isNullable ? "System.Guid?" : "System.Guid";
            }

            if (schema.Format == JsonFormatStrings.Base64 || schema.Format == JsonFormatStrings.Byte)
            {
                return "byte[]" + nullableReferenceType;
            }

#pragma warning restore 618

            if (schema.Format == TSqlJsonFormatStrings.Max)
            {
                return Settings.LongStringType;
            }

            return Settings.AnyType;
        }

        private static string ResolveBoolean(bool isNullable)
        {
            return isNullable ? "bit" : "bit";
        }

        private string ResolveInteger(JsonSchema schema, bool isNullable, string typeNameHint)
        {
            if (schema.Format == JsonFormatStrings.Byte)
            {
                return isNullable ? "byte" : "byte";
            }

            // UI / mapping Overwrite Type uses "long"; some agents historically wrote "bigint".
            // Both must produce SQL bigint — unrecognized format falls through to int.
            if (schema.Format == JsonFormatStrings.Long
                || string.Equals(schema.Format, "long", StringComparison.OrdinalIgnoreCase)
                || string.Equals(schema.Format, "bigint", StringComparison.OrdinalIgnoreCase)
                || string.Equals(schema.Format, "int64", StringComparison.OrdinalIgnoreCase))
            {
                return isNullable ? "bigint" : "bigint";
            }

            if (schema.Minimum.HasValue || schema.Maximum.HasValue)
            {
                if (string.IsNullOrEmpty(schema.Format) && schema.Type == JsonObjectType.Integer)
                {
                    // If min/max is defined and not compatible with int32 => use int64
                    if (schema.Minimum < int.MinValue ||
                        schema.Minimum > int.MaxValue ||
                        schema.Maximum < int.MinValue ||
                        schema.Maximum > int.MaxValue)
                    {
                        return isNullable ? "long?" : "long";
                    }
                }
            }

            return isNullable ? "int" : "int";
        }

        private static string ResolveNumber(JsonSchema schema, bool isNullable)
        {
            if (schema.Format == JsonFormatStrings.Decimal)
            {
                return isNullable ? "decimal" : "decimal";
            }

            if (schema.Format == JsonFormatStrings.Float)
            {
                return isNullable ? "float" : "float";
            }

            return isNullable ? "float" : "float";
        }

        private string ResolveArrayOrTuple(JsonSchema schema)
        {
            //return Settings.StringType;

            if (schema.Item != null)
            {
                RegisterSchemaDefinitions(schema.Definitions);
                var itemTypeNameHint = (schema as JsonSchemaProperty)?.Name;
                var itemType = Resolve(schema.Item, schema.Item.IsNullable(Settings.SchemaType), itemTypeNameHint);
                return string.Format(Settings.ArrayType);
            }

            if (schema.Items != null && schema.Items.Count > 0)
            {
                var tupleTypes = schema.Items
                    .Select(i => Resolve(i, i.IsNullable(Settings.SchemaType), null))
                    .ToArray();

                return string.Format("System.Tuple<" + string.Join(", ", tupleTypes) + ">");
            }

            return Settings.ArrayType;
        }

        private string ResolveDictionary(JsonSchema schema)
        {
            var valueType = ResolveDictionaryValueType(schema, "object");
            var keyType = ResolveDictionaryKeyType(schema, "string");
            return string.Format(Settings.DictionaryType + "<{0}, {1}>", keyType, valueType);
        }
    }
}
