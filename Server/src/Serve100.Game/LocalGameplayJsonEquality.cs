using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

[assembly: InternalsVisibleTo("Serve100.Tests")]

namespace Serve100.Game;

internal static class LocalGameplayJsonEquality
{
    // Only type contracts are retained. Never memoize an instance's values or
    // equality: immutable collection views can still wrap caller-owned arrays.
    private enum Comparison : byte { KnownEqual,KnownDifferent,Unknown }
    private static readonly ConcurrentDictionary<Type,Func<object,object,int,Comparison>> Comparers=new();
    private static readonly ConcurrentDictionary<Type,Func<object,int,bool>> Validators=new();

    internal static bool Same(LocalGameplayProfile a,LocalGameplayProfile b)
    {
        if(ReferenceEquals(a,b))return true;
        // A known difference is returned only after every participating node
        // proves safe. Unsupported shapes still use the original serializer,
        // including failures after an earlier unequal property.
        return Compare(typeof(LocalGameplayProfile),a,b,0) switch
        {
            Comparison.KnownEqual=>true,
            Comparison.KnownDifferent=>false,
            _=>Same(a,b,ArrayPool<byte>.Shared,4096)
        };
    }

    private static Comparison Compare(Type type,object? a,object? b,int depth)
    {
        if(a is null||b is null)
        {
            if(a is null&&b is null)return Comparison.KnownEqual;
            return IsSerializable(type,a??b,depth)?Comparison.KnownDifferent:Comparison.Unknown;
        }
        if(depth>=64)return Comparison.Unknown; // Let the serializer enforce its depth/cycle contract.
        if(!type.IsValueType&&ReferenceEquals(a,b))
            return IsSerializable(type,a,depth)?Comparison.KnownEqual:Comparison.Unknown;
        return Comparers.GetOrAdd(type,BuildComparer)(a,b,depth);
    }

    private static bool IsSerializable(Type type,object? value,int depth)
    {
        if(value is null)return true;
        if(depth>=64)return false;
        return Validators.GetOrAdd(type,BuildValidator)(value,depth);
    }

    private static bool TryGetObjectMembers(Type type,out List<JsonMember> members)
    {
        members=[];
        // Restrict reflection to the published Game models. Special converters,
        // callbacks, extension data, polymorphism and unknown types use JSON.
        if(type.Assembly!=typeof(LocalGameplayProfile).Assembly||!type.IsSealed&&!type.IsValueType)
            return false;
        JsonTypeInfo info=JsonSerializerOptions.Default.GetTypeInfo(type);
        if(info.Kind!=JsonTypeInfoKind.Object||info.PolymorphismOptions is not null||info.NumberHandling is not null
            ||info.OnSerializing is not null||info.OnSerialized is not null)
            return false;
        foreach(JsonPropertyInfo property in info.Properties)
        {
            var ignore=property.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute),true)
                .Cast<JsonIgnoreAttribute>().SingleOrDefault()?.Condition??JsonIgnoreCondition.Never;
            if(ignore==JsonIgnoreCondition.Always)continue;
            if(property.Get is null)continue;
            bool supportedCustomConverter=property.CustomConverter is CompactImmutableByteArrayJsonConverter
                &&property.PropertyType==typeof(ImmutableArray<byte>);
            if(property.IsExtensionData||(property.CustomConverter is not null&&!supportedCustomConverter)||property.NumberHandling is not null
                ||ignore is not (JsonIgnoreCondition.Never or JsonIgnoreCondition.WhenWritingNull or JsonIgnoreCondition.WhenWritingDefault)
                ||property.AttributeProvider is not PropertyInfo member
                ||member.GetMethod?.IsDefined(typeof(CompilerGeneratedAttribute),true)!=true&&!PureModelGetter(member))
                return false;
            // A zero-initialized box matches default(T), including value types
            // with an explicit parameterless constructor.
            object? defaultValue=ignore==JsonIgnoreCondition.WhenWritingDefault&&property.PropertyType.IsValueType
                ?Array.CreateInstance(property.PropertyType,1).GetValue(0):null;
            members.Add(new(property,ignore,defaultValue));
        }
        return true;
    }

    private static Func<object,int,bool> BuildValidator(Type type)
    {
        if(type.IsDefined(typeof(JsonConverterAttribute),true))return static(_,_)=>false;
        if(DirectScalar(type))return static(_,_)=>true;
        if(type==typeof(double))return static(v,_)=>double.IsFinite((double)v);
        if(type==typeof(float))return static(v,_)=>float.IsFinite((float)v);
        if(type==typeof(DateTimeOffset)||type==typeof(DateTime))return static(_,_)=>true;
        if(type==typeof(string))return static(v,_)=>WellFormedUtf16((string)v);
        if(Nullable.GetUnderlyingType(type) is {} underlying)return(v,depth)=>IsSerializable(underlying,v,depth);
        if(type.IsArray&&type.GetArrayRank()==1)return ValidatorCollection(nameof(ValidArray),[type.GetElementType()!]);
        if(type.IsGenericType)
        {
            Type definition=type.GetGenericTypeDefinition();
            if(definition==typeof(ImmutableArray<>))return ValidatorCollection(nameof(ValidImmutableArray),type.GenericTypeArguments);
            if(definition==typeof(ImmutableHashSet<>))return ValidatorCollection(nameof(ValidImmutableSet),type.GenericTypeArguments);
            if(definition==typeof(ImmutableDictionary<,>)&&DictionaryKey(type.GenericTypeArguments[0]))
                return ValidatorCollection(nameof(ValidImmutableDictionary),type.GenericTypeArguments);
        }
        if(!TryGetObjectMembers(type,out var members))
            return static(_,_)=>false;
        var toValidate=members.Where(m=>!AlwaysSerializable(m.Property.PropertyType)||CheckedDerivedGetter(m.Property)).ToArray();
        if(toValidate.Length==0)return static(_,_)=>true;
        var contract=toValidate.Select(member=>(Member:member,Direct:TryBuildDirectValidator(type,member))).ToArray();
        return(value,depth)=>
        {
            foreach(var entry in contract)
            {
                if(entry.Direct is {} direct)
                {
                    if(!direct(value,depth))return false;
                    continue;
                }
                var member=entry.Member;
                object? child;
                try { child=member.Property.Get!(value); }
                catch (OverflowException) { return false; }
                if(!member.Writes(value,child))continue;
                if(!IsSerializable(member.Property.PropertyType,child,depth+1))return false;
            }
            return true;
        };
    }

    private static bool AlwaysSerializable(Type type)
    {
        var underlying=Nullable.GetUnderlyingType(type)??type;
        if(DirectScalar(underlying)||underlying==typeof(DateTimeOffset)||underlying==typeof(DateTime))return true;
        if(!underlying.IsValueType||underlying.IsPrimitive||underlying.IsDefined(typeof(JsonConverterAttribute),true))return false;
        if(!TryGetObjectMembers(underlying,out var members))return false;
        foreach(var member in members)
        {
            if(!AlwaysSerializable(member.Property.PropertyType))return false;
        }
        return true;
    }

    private static Func<object,object,int,Comparison> BuildComparer(Type type)
    {
        if(type.IsDefined(typeof(JsonConverterAttribute),true))return static(_,_,_)=>Comparison.Unknown;
        if(DirectScalar(type))return static(a,b,_)=>Known(a.Equals(b));
        if(type==typeof(double))return static(a,b,_)=>double.IsFinite((double)a)&&double.IsFinite((double)b)
            ?Known((double)a==(double)b):Comparison.Unknown;
        if(type==typeof(float))return static(a,b,_)=>float.IsFinite((float)a)&&float.IsFinite((float)b)
            ?Known((float)a==(float)b):Comparison.Unknown;
        if(type==typeof(DateTimeOffset))return static(a,b,_)=>Known(((DateTimeOffset)a).EqualsExact((DateTimeOffset)b));
        if(type==typeof(DateTime))return static(a,b,_)=>Known(((DateTime)a).Ticks==((DateTime)b).Ticks&&((DateTime)a).Kind==((DateTime)b).Kind);
        if(type==typeof(string))return static(a,b,_)=>WellFormedUtf16((string)a)&&WellFormedUtf16((string)b)
            ?Known(StringComparer.Ordinal.Equals((string)a,(string)b)):Comparison.Unknown;
        if(Nullable.GetUnderlyingType(type) is {} underlying)return(a,b,depth)=>Compare(underlying,a,b,depth);
        if(type.IsArray&&type.GetArrayRank()==1)return CollectionComparer(nameof(SameArray),[type.GetElementType()!]);
        if(type.IsGenericType)
        {
            Type definition=type.GetGenericTypeDefinition();
            if(definition==typeof(ImmutableArray<>))return CollectionComparer(nameof(SameImmutableArray),type.GenericTypeArguments);
            if(definition==typeof(ImmutableHashSet<>))return CollectionComparer(nameof(SameImmutableSetSequence),type.GenericTypeArguments);
            if(definition==typeof(ImmutableDictionary<,>)&&DictionaryKey(type.GenericTypeArguments[0]))
                return CollectionComparer(nameof(SameImmutableDictionary),type.GenericTypeArguments);
        }
        if(!TryGetObjectMembers(type,out var members))
            return static(_,_,_)=>Comparison.Unknown;
        var contract=members.Select(member=>(Member:member,Direct:TryBuildDirectComparer(type,member))).ToArray();
        return(a,b,depth)=>
        {
            Comparison result=Comparison.KnownEqual;
            foreach(var entry in contract)
            {
                if(entry.Direct is {} direct&&depth+1<64)
                {
                    Comparison directResult=direct(a,b,depth);
                    if(directResult==Comparison.Unknown)return Comparison.Unknown;
                    if(directResult==Comparison.KnownDifferent)result=Comparison.KnownDifferent;
                    continue;
                }
                var member=entry.Member;
                object? left,right;
                try { left=member.Property.Get!(a);right=member.Property.Get!(b); }
                catch (OverflowException) { return Comparison.Unknown; }
                bool writeLeft=member.Writes(a,left),writeRight=member.Writes(b,right);
                if(writeLeft!=writeRight)
                {
                    // One side omits this property while the other writes it. Prove the
                    // written subtree is serializable so we never hide a serializer error,
                    // then record a known difference without falling back to full JSON.
                    if(!IsSerializable(member.Property.PropertyType,writeLeft?left:right,depth+1))
                        return Comparison.Unknown;
                    result=Comparison.KnownDifferent;
                    continue;
                }
                if(!writeLeft)continue;
                Comparison current=Compare(member.Property.PropertyType,left,right,depth+1);
                if(current==Comparison.Unknown)return Comparison.Unknown;
                if(current==Comparison.KnownDifferent)result=current;
            }
            return result;
        };
    }

    private static Func<object,int,bool>? TryBuildDirectValidator(Type ownerType,JsonMember member)
    {
        if(ownerType.IsValueType||member.Property.ShouldSerialize is not null)return null;
        if(member.Property.CustomConverter is CompactImmutableByteArrayJsonConverter)
            return BindMember<Func<object,int,bool>>(nameof(CompactByteArrayValidatorMember),[ownerType],member);
        Type propType=member.Property.PropertyType;
        if(propType==typeof(string))
            return BindMember<Func<object,int,bool>>(nameof(StringValidatorMember),[ownerType],member);
        if(propType==typeof(double))
            return BindMember<Func<object,int,bool>>(nameof(DoubleValidatorMember),[ownerType],member);
        if(propType==typeof(float))
            return BindMember<Func<object,int,bool>>(nameof(FloatValidatorMember),[ownerType],member);
        if(propType==typeof(double?))
            return BindMember<Func<object,int,bool>>(nameof(NullableDoubleValidatorMember),[ownerType],member);
        if(propType==typeof(float?))
            return BindMember<Func<object,int,bool>>(nameof(NullableFloatValidatorMember),[ownerType],member);
        if(propType.IsGenericType&&propType.GetGenericTypeDefinition()==typeof(ImmutableArray<>))
            return BindMember<Func<object,int,bool>>(nameof(ImmutableArrayValidatorMember),[ownerType,propType.GenericTypeArguments[0]],member);
        if(!propType.IsValueType&&propType.IsSealed&&!propType.IsArray&&!propType.IsDefined(typeof(JsonConverterAttribute),true))
            return BindMember<Func<object,int,bool>>(nameof(ReferenceValidatorMember),[ownerType,propType],member);
        return null;
    }

    private static Func<object,object,int,Comparison>? TryBuildDirectComparer(Type ownerType,JsonMember member)
    {
        if(ownerType.IsValueType||member.Property.ShouldSerialize is not null)return null;
        if(member.Property.CustomConverter is CompactImmutableByteArrayJsonConverter)
            return BindMember<Func<object,object,int,Comparison>>(nameof(CompactByteArrayComparerMember),[ownerType],member);
        Type propType=member.Property.PropertyType;
        if(DirectScalar(propType)&&member.Ignore is JsonIgnoreCondition.Never or JsonIgnoreCondition.WhenWritingDefault)
        {
            if(CheckedDerivedGetter(member.Property))
                return BindMember<Func<object,object,int,Comparison>>(nameof(CheckedScalarMember),[ownerType,propType],member);
            return BindMember<Func<object,object,int,Comparison>>(nameof(ScalarMember),[ownerType,propType],member);
        }
        if(Nullable.GetUnderlyingType(propType) is {} underlying)
        {
            if(DirectScalar(underlying))
                return BindMember<Func<object,object,int,Comparison>>(nameof(NullableScalarMember),[ownerType,underlying],member);
            if(underlying==typeof(double))
                return BindMember<Func<object,object,int,Comparison>>(nameof(NullableDoubleMember),[ownerType],member);
            if(underlying==typeof(float))
                return BindMember<Func<object,object,int,Comparison>>(nameof(NullableFloatMember),[ownerType],member);
            if(underlying==typeof(DateTimeOffset))
                return BindMember<Func<object,object,int,Comparison>>(nameof(NullableDateTimeOffsetMember),[ownerType],member);
            if(underlying==typeof(DateTime))
                return BindMember<Func<object,object,int,Comparison>>(nameof(NullableDateTimeMember),[ownerType],member);
        }
        if(propType==typeof(double))
            return BindMember<Func<object,object,int,Comparison>>(nameof(DoubleMember),[ownerType],member);
        if(propType==typeof(float))
            return BindMember<Func<object,object,int,Comparison>>(nameof(FloatMember),[ownerType],member);
        if(propType==typeof(DateTimeOffset)&&member.Ignore==JsonIgnoreCondition.Never)
            return BindMember<Func<object,object,int,Comparison>>(nameof(DateTimeOffsetMember),[ownerType],member);
        if(propType==typeof(DateTime)&&member.Ignore==JsonIgnoreCondition.Never)
            return BindMember<Func<object,object,int,Comparison>>(nameof(DateTimeMember),[ownerType],member);
        if(propType==typeof(string))
            return BindMember<Func<object,object,int,Comparison>>(nameof(StringMember),[ownerType],member);
        if(propType.IsGenericType&&propType.GetGenericTypeDefinition()==typeof(ImmutableArray<>))
            return BindMember<Func<object,object,int,Comparison>>(nameof(ImmutableArrayComparerMember),[ownerType,propType.GenericTypeArguments[0]],member);
        if(!propType.IsValueType&&propType.IsSealed&&!propType.IsArray&&!propType.IsDefined(typeof(JsonConverterAttribute),true))
            return BindMember<Func<object,object,int,Comparison>>(nameof(ReferenceComparerMember),[ownerType,propType],member);
        return null;
    }

    private static TDelegate BindMember<TDelegate>(string method,Type[] typeArguments,JsonMember member) where TDelegate:Delegate=>
        typeof(LocalGameplayJsonEquality).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static)!
            .MakeGenericMethod(typeArguments)
            .CreateDelegate<Func<JsonMember,TDelegate>>()(member);

    private static Func<TOwner,TValue> MemberGetter<TOwner,TValue>(JsonMember member)=>
        ((PropertyInfo)member.Property.AttributeProvider!).GetMethod!.CreateDelegate<Func<TOwner,TValue>>();

    private static Func<object,int,bool> StringValidatorMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,string?>(member);
        return(owner,depth)=>get((TOwner)owner) is not {} s||(depth+1<64&&WellFormedUtf16(s));
    }

    private static Func<object,int,bool> DoubleValidatorMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,double>(member);
        bool skipDefault=member.Ignore==JsonIgnoreCondition.WhenWritingDefault;
        return(owner,depth)=>
        {
            double v=get((TOwner)owner);
            if(skipDefault&&v==0d)return true;
            return depth+1<64&&double.IsFinite(v);
        };
    }

    private static Func<object,int,bool> FloatValidatorMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,float>(member);
        bool skipDefault=member.Ignore==JsonIgnoreCondition.WhenWritingDefault;
        return(owner,depth)=>
        {
            float v=get((TOwner)owner);
            if(skipDefault&&v==0f)return true;
            return depth+1<64&&float.IsFinite(v);
        };
    }

    private static Func<object,int,bool> NullableDoubleValidatorMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,double?>(member);
        return(owner,depth)=>get((TOwner)owner) is not {} v||(depth+1<64&&double.IsFinite(v));
    }

    private static Func<object,int,bool> NullableFloatValidatorMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,float?>(member);
        return(owner,depth)=>get((TOwner)owner) is not {} v||(depth+1<64&&float.IsFinite(v));
    }

    private static Func<object,int,bool> CompactByteArrayValidatorMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,ImmutableArray<byte>>(member);
        bool skipDefault=member.Ignore==JsonIgnoreCondition.WhenWritingDefault;
        return(owner,depth)=>
        {
            var items=get((TOwner)owner);
            if(skipDefault&&items.IsDefault)return true;
            return depth+1<64;
        };
    }

    private static Func<object,object,int,Comparison> CompactByteArrayComparerMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,ImmutableArray<byte>>(member);
        bool skipDefault=member.Ignore==JsonIgnoreCondition.WhenWritingDefault;
        return(a,b,depth)=>
        {
            var left=get((TOwner)a);var right=get((TOwner)b);
            if(left.IsDefault&&right.IsDefault)
                return skipDefault||depth+1<64?Comparison.KnownEqual:Comparison.Unknown;
            if(depth+1>=64)return Comparison.Unknown;
            if(left.IsDefault||right.IsDefault)return Comparison.KnownDifferent;
            if(left.Equals(right))return Comparison.KnownEqual;
            return Known(left.AsSpan().SequenceEqual(right.AsSpan()));
        };
    }

    private static Func<object,int,bool> ImmutableArrayValidatorMember<TOwner,TElement>(JsonMember member)
    {
        var get=MemberGetter<TOwner,ImmutableArray<TElement>>(member);
        bool skipDefault=member.Ignore==JsonIgnoreCondition.WhenWritingDefault;
        return(owner,depth)=>
        {
            var items=get((TOwner)owner);
            if(items.IsDefault)return skipDefault;
            if(depth+1>=64)return false;
            return ValidImmutableArrayTyped(items,depth+1);
        };
    }

    private static Func<object,int,bool> ReferenceValidatorMember<TOwner,TValue>(JsonMember member) where TValue:class
    {
        var get=MemberGetter<TOwner,TValue?>(member);
        Func<object,int,bool>? validate=null;
        return(owner,depth)=>get((TOwner)owner) is not {} child
            ||(depth+1<64&&(validate??=Validators.GetOrAdd(typeof(TValue),BuildValidator))(child,depth+1));
    }

    private static Func<object,object,int,Comparison> ReferenceComparerMember<TOwner,TValue>(JsonMember member) where TValue:class
    {
        var get=MemberGetter<TOwner,TValue?>(member);
        Func<object,int,bool>? validate=null;
        Func<object,object,int,Comparison>? compare=null;
        return(a,b,depth)=>
        {
            TValue? l=get((TOwner)a),r=get((TOwner)b);
            if(l is null&&r is null)return Comparison.KnownEqual;
            if(depth+1>=64)return Comparison.Unknown;
            if(l is null||r is null)
                return(validate??=Validators.GetOrAdd(typeof(TValue),BuildValidator))(l??r!,depth+1)
                    ?Comparison.KnownDifferent:Comparison.Unknown;
            if(ReferenceEquals(l,r))
                return(validate??=Validators.GetOrAdd(typeof(TValue),BuildValidator))(l,depth+1)
                    ?Comparison.KnownEqual:Comparison.Unknown;
            return(compare??=Comparers.GetOrAdd(typeof(TValue),BuildComparer))(l,r,depth+1);
        };
    }

    // JsonPropertyInfo.Get boxes every numeric/bool/Guid/ImmutableArray property.
    // Typed accessors keep the same reviewed getter and comparison without boxing.
    private static Func<object,object,int,Comparison> ScalarMember<TOwner,TValue>(JsonMember member)
    {
        var get=MemberGetter<TOwner,TValue>(member);
        return(a,b,_)=>Known(EqualityComparer<TValue>.Default.Equals(get((TOwner)a),get((TOwner)b)));
    }

    private static Func<object,object,int,Comparison> CheckedScalarMember<TOwner,TValue>(JsonMember member)
    {
        var get=MemberGetter<TOwner,TValue>(member);
        return(a,b,_)=>
        {
            try { return Known(EqualityComparer<TValue>.Default.Equals(get((TOwner)a),get((TOwner)b))); }
            catch (OverflowException) { return Comparison.Unknown; }
        };
    }

    private static Func<object,object,int,Comparison> NullableScalarMember<TOwner,TValue>(JsonMember member) where TValue:struct
    {
        var get=MemberGetter<TOwner,TValue?>(member);
        return(a,b,_)=>Known(EqualityComparer<TValue?>.Default.Equals(get((TOwner)a),get((TOwner)b)));
    }

    private static Func<object,object,int,Comparison> DoubleMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,double>(member);
        bool skipDefault=member.Ignore==JsonIgnoreCondition.WhenWritingDefault;
        return(a,b,_)=>
        {
            double l=get((TOwner)a),r=get((TOwner)b);
            bool wl=!skipDefault||l!=0d,wr=!skipDefault||r!=0d;
            if(!wl&&!wr)return Comparison.KnownEqual;
            if((wl&&!double.IsFinite(l))||(wr&&!double.IsFinite(r)))return Comparison.Unknown;
            return Known(wl==wr&&l==r);
        };
    }

    private static Func<object,object,int,Comparison> FloatMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,float>(member);
        bool skipDefault=member.Ignore==JsonIgnoreCondition.WhenWritingDefault;
        return(a,b,_)=>
        {
            float l=get((TOwner)a),r=get((TOwner)b);
            bool wl=!skipDefault||l!=0f,wr=!skipDefault||r!=0f;
            if(!wl&&!wr)return Comparison.KnownEqual;
            if((wl&&!float.IsFinite(l))||(wr&&!float.IsFinite(r)))return Comparison.Unknown;
            return Known(wl==wr&&l==r);
        };
    }

    private static Func<object,object,int,Comparison> NullableDoubleMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,double?>(member);
        return(a,b,_)=>
        {
            double? l=get((TOwner)a),r=get((TOwner)b);
            if(!l.HasValue&&!r.HasValue)return Comparison.KnownEqual;
            if((l.HasValue&&!double.IsFinite(l.Value))||(r.HasValue&&!double.IsFinite(r.Value)))return Comparison.Unknown;
            return Known(l.HasValue==r.HasValue&&l!.Value==r!.Value);
        };
    }

    private static Func<object,object,int,Comparison> NullableFloatMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,float?>(member);
        return(a,b,_)=>
        {
            float? l=get((TOwner)a),r=get((TOwner)b);
            if(!l.HasValue&&!r.HasValue)return Comparison.KnownEqual;
            if((l.HasValue&&!float.IsFinite(l.Value))||(r.HasValue&&!float.IsFinite(r.Value)))return Comparison.Unknown;
            return Known(l.HasValue==r.HasValue&&l!.Value==r!.Value);
        };
    }

    private static Func<object,object,int,Comparison> DateTimeOffsetMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,DateTimeOffset>(member);
        return(a,b,_)=>Known(get((TOwner)a).EqualsExact(get((TOwner)b)));
    }

    private static Func<object,object,int,Comparison> NullableDateTimeOffsetMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,DateTimeOffset?>(member);
        return(a,b,_)=>
        {
            DateTimeOffset? l=get((TOwner)a),r=get((TOwner)b);
            if(!l.HasValue||!r.HasValue)return Known(l.HasValue==r.HasValue);
            return Known(l.Value.EqualsExact(r.Value));
        };
    }

    private static Func<object,object,int,Comparison> DateTimeMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,DateTime>(member);
        return(a,b,_)=>
        {
            DateTime l=get((TOwner)a),r=get((TOwner)b);
            return Known(l.Ticks==r.Ticks&&l.Kind==r.Kind);
        };
    }

    private static Func<object,object,int,Comparison> NullableDateTimeMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,DateTime?>(member);
        return(a,b,_)=>
        {
            DateTime? l=get((TOwner)a),r=get((TOwner)b);
            if(!l.HasValue||!r.HasValue)return Known(l.HasValue==r.HasValue);
            return Known(l.Value.Ticks==r.Value.Ticks&&l.Value.Kind==r.Value.Kind);
        };
    }

    private static Func<object,object,int,Comparison> StringMember<TOwner>(JsonMember member)
    {
        var get=MemberGetter<TOwner,string?>(member);
        return(a,b,_)=>
        {
            string? l=get((TOwner)a),r=get((TOwner)b);
            if(ReferenceEquals(l,r))return l is null||WellFormedUtf16(l)?Comparison.KnownEqual:Comparison.Unknown;
            if(l is null)return WellFormedUtf16(r!)?Comparison.KnownDifferent:Comparison.Unknown;
            if(r is null)return WellFormedUtf16(l)?Comparison.KnownDifferent:Comparison.Unknown;
            return WellFormedUtf16(l)&&WellFormedUtf16(r)?Known(StringComparer.Ordinal.Equals(l,r)):Comparison.Unknown;
        };
    }

    private static Func<object,object,int,Comparison> ImmutableArrayComparerMember<TOwner,TElement>(JsonMember member)
    {
        var get=MemberGetter<TOwner,ImmutableArray<TElement>>(member);
        bool skipDefault=member.Ignore==JsonIgnoreCondition.WhenWritingDefault;
        return(a,b,depth)=>
        {
            var left=get((TOwner)a);var right=get((TOwner)b);
            if(skipDefault)
            {
                if(left.IsDefault&&right.IsDefault)return Comparison.KnownEqual;
                if(left.IsDefault)return ValidImmutableArrayTyped(right,depth+1)?Comparison.KnownDifferent:Comparison.Unknown;
                if(right.IsDefault)return ValidImmutableArrayTyped(left,depth+1)?Comparison.KnownDifferent:Comparison.Unknown;
            }
            return CompareImmutableArrayTyped(left,right,depth+1);
        };
    }

    // These serialized getters only derive values from the model's own fields.
    // A populated mailbox or equipment template must not force both complete
    // profiles through JSON. Still read and compare each derived value, and
    // retain the serializer fallback for every unreviewed/custom getter.
    private static bool CheckedDerivedGetter(JsonPropertyInfo property)=>
        property.AttributeProvider is PropertyInfo member
        &&(member.DeclaringType==typeof(LocalAuctionListing)&&member.Name==nameof(LocalAuctionListing.Price)
            ||member.DeclaringType==typeof(LocalAuctionSale)&&member.Name==nameof(LocalAuctionSale.Gross));

    private static bool PureModelGetter(PropertyInfo member)=>
        member.DeclaringType==typeof(LocalItemTemplate)&&member.Name is nameof(LocalItemTemplate.WornSlotIsNative)
            or "StoredAccountMaterialInventory"
        ||member.DeclaringType==typeof(LocalWeaponQualification)&&member.Name==nameof(LocalWeaponQualification.Valid)
        ||member.DeclaringType==typeof(LocalMythologyState)&&member.Name==nameof(LocalMythologyState.Valid)
        ||member.DeclaringType==typeof(LocalMail)&&member.Name==nameof(LocalMail.FullyClaimed)
        ||member.DeclaringType==typeof(LocalCharacterRenameState)&&member.Name==nameof(LocalCharacterRenameState.Pending)
        ||member.DeclaringType==typeof(LocalAuctionListing)&&member.Name==nameof(LocalAuctionListing.Price)
        ||member.DeclaringType==typeof(LocalAuctionSale)&&member.Name==nameof(LocalAuctionSale.Gross)
        ||member.DeclaringType==typeof(LocalEquipmentSpecificitySelection)&&member.Name is nameof(LocalEquipmentSpecificitySelection.SelectedCount) or nameof(LocalEquipmentSpecificitySelection.IsEmpty);

    private sealed record JsonMember(JsonPropertyInfo Property,JsonIgnoreCondition Ignore,object? DefaultValue)
    {
        internal bool Writes(object owner,object? value)=>
            (Property.ShouldSerialize?.Invoke(owner,value)??true)&&(Ignore switch
            {
                JsonIgnoreCondition.WhenWritingNull=>value is not null,
                JsonIgnoreCondition.WhenWritingDefault=>!Equals(value,DefaultValue),
                _=>true
            });
    }

    private static Func<object,object,int,Comparison> CollectionComparer(string method,Type[] arguments)=>
        typeof(LocalGameplayJsonEquality).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static)!
            .MakeGenericMethod(arguments).CreateDelegate<Func<object,object,int,Comparison>>();

    private static Func<object,int,bool> ValidatorCollection(string method,Type[] arguments)=>
        typeof(LocalGameplayJsonEquality).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static)!
            .MakeGenericMethod(arguments).CreateDelegate<Func<object,int,bool>>();

    private static Comparison Known(bool equal)=>equal?Comparison.KnownEqual:Comparison.KnownDifferent;

    private static bool DirectScalar(Type type)=>type.IsEnum&&!type.IsDefined(typeof(JsonConverterAttribute),true)
        ||type==typeof(bool)||type==typeof(byte)||type==typeof(sbyte)
        ||type==typeof(short)||type==typeof(ushort)||type==typeof(int)||type==typeof(uint)||type==typeof(long)||type==typeof(ulong)
        ||type==typeof(Guid)||type==typeof(decimal);

    private static bool DictionaryKey(Type type)=>DirectScalar(type)&&type!=typeof(decimal)||type==typeof(string);

    private static class Scalar<T>
    {
        internal static readonly bool Direct=DirectScalar(typeof(T));
        internal static readonly bool AlwaysValid=AlwaysSerializable(typeof(T));
    }

    private static Comparison CompareElement<T>(T a,T b,int depth)=>Scalar<T>.Direct
        ?Known(EqualityComparer<T>.Default.Equals(a,b)):Compare(typeof(T),a,b,depth);

    private static bool ValidElement<T>(T value,int depth)=>Scalar<T>.Direct
        ||(Scalar<T>.AlwaysValid&&depth<64)||IsSerializable(typeof(T),value,depth);

    private static bool ValidArray<T>(object a,int depth)
    {
        var items=(T[])a;
        if(Scalar<T>.Direct||(Scalar<T>.AlwaysValid&&depth+1<64))return true;
        if(items.Length==0)return true;
        var validate=Validators.GetOrAdd(typeof(T),BuildValidator);
        for(int i=0;i<items.Length;i++)
        {
            var item=items[i];
            if(item is not null&&(depth+1>=64||!validate(item,depth+1)))return false;
        }
        return true;
    }

    private static bool ValidImmutableArray<T>(object a,int depth)=>ValidImmutableArrayTyped((ImmutableArray<T>)a,depth);

    private static class ValidatorCache<T>
    {
        internal static readonly Func<object,int,bool> Instance=Validators.GetOrAdd(typeof(T),BuildValidator);
    }

    private static bool ValidImmutableArrayTyped<T>(ImmutableArray<T> items,int depth)
    {
        if(items.IsDefault)return false;
        if(Scalar<T>.Direct||(Scalar<T>.AlwaysValid&&depth+1<64))return true;
        if(items.Length==0)return true;
        var validate=ValidatorCache<T>.Instance;
        for(int i=0;i<items.Length;i++)
        {
            var item=items[i];
            if(item is not null&&(depth+1>=64||!validate(item,depth+1)))return false;
        }
        return true;
    }

    private static bool ValidImmutableSet<T>(object a,int depth)
    {
        var items=(ImmutableHashSet<T>)a;
        if(Scalar<T>.Direct||(Scalar<T>.AlwaysValid&&depth+1<64))return true;
        if(items.Count==0)return true;
        var validate=Validators.GetOrAdd(typeof(T),BuildValidator);
        foreach(var item in items)
        {
            if(item is not null&&(depth+1>=64||!validate(item,depth+1)))return false;
        }
        return true;
    }

    private static bool ValidImmutableDictionary<TKey,TValue>(object a,int depth) where TKey:notnull
    {
        var dict=(ImmutableDictionary<TKey,TValue>)a;
        if(Scalar<TKey>.Direct&&(Scalar<TValue>.Direct||(Scalar<TValue>.AlwaysValid&&depth+1<64)))return true;
        if(dict.Count==0)return true;
        var validateValue=Scalar<TValue>.Direct||(Scalar<TValue>.AlwaysValid&&depth+1<64)
            ?null:Validators.GetOrAdd(typeof(TValue),BuildValidator);
        foreach(var pair in dict)
        {
            if(pair.Key is string text&&!WellFormedUtf16(text))return false;
            if(validateValue is not null&&pair.Value is not null&&(depth+1>=64||!validateValue(pair.Value,depth+1)))return false;
        }
        return true;
    }

    private static Comparison SameArray<T>(object a,object b,int depth)
    {
        var left=(T[])a;var right=(T[])b;
        if(ReferenceEquals(left,right))
            return ValidArray<T>(left,depth)?Comparison.KnownEqual:Comparison.Unknown;
        if(left.Length!=right.Length)
            return ValidArray<T>(left,depth)&&ValidArray<T>(right,depth)?Comparison.KnownDifferent:Comparison.Unknown;
        Comparison result=Comparison.KnownEqual;
        for(int i=0;i<left.Length;i++)
        {
            Comparison current=CompareElement(left[i],right[i],depth+1);
            if(current==Comparison.Unknown)return Comparison.Unknown;
            if(current==Comparison.KnownDifferent)result=current;
        }
        return result;
    }

    private static Comparison SameImmutableArray<T>(object a,object b,int depth)=>
        CompareImmutableArrayTyped((ImmutableArray<T>)a,(ImmutableArray<T>)b,depth);

    private static Comparison CompareImmutableArrayTyped<T>(ImmutableArray<T> left,ImmutableArray<T> right,int depth)
    {
        // Default arrays fail serialization; equality must not conceal them.
        if(left.IsDefault||right.IsDefault)return Comparison.Unknown;
        if(left.Equals(right))
            return ValidImmutableArrayTyped(left,depth)?Comparison.KnownEqual:Comparison.Unknown;
        if(left.Length!=right.Length)
            return ValidImmutableArrayTyped(left,depth)&&ValidImmutableArrayTyped(right,depth)?Comparison.KnownDifferent:Comparison.Unknown;
        Comparison result=Comparison.KnownEqual;
        for(int i=0;i<left.Length;i++)
        {
            Comparison current=CompareElement(left[i],right[i],depth+1);
            if(current==Comparison.Unknown)return Comparison.Unknown;
            if(current==Comparison.KnownDifferent)result=current;
        }
        return result;
    }

    private static Comparison SameImmutableSetSequence<T>(object a,object b,int depth)
    {
        var left=(ImmutableHashSet<T>)a;var right=(ImmutableHashSet<T>)b;
        if(ReferenceEquals(left,right))
            return ValidImmutableSet<T>(left,depth)?Comparison.KnownEqual:Comparison.Unknown;
        if(left.Count!=right.Count)
            return ValidImmutableSet<T>(left,depth)&&ValidImmutableSet<T>(right,depth)?Comparison.KnownDifferent:Comparison.Unknown;
        // A hash set is serialized as an array. Its JSON order still matters.
        using var first=left.GetEnumerator();using var second=right.GetEnumerator();
        Comparison result=Comparison.KnownEqual;
        while(first.MoveNext())
        {
            if(!second.MoveNext())return Comparison.Unknown;
            Comparison current=CompareElement(first.Current,second.Current,depth+1);
            if(current==Comparison.Unknown)return Comparison.Unknown;
            if(current==Comparison.KnownDifferent)result=current;
        }
        return second.MoveNext()?Comparison.Unknown:result;
    }

    private static Comparison SameImmutableDictionary<TKey,TValue>(object a,object b,int depth) where TKey:notnull
    {
        var left=(ImmutableDictionary<TKey,TValue>)a;var right=(ImmutableDictionary<TKey,TValue>)b;
        if(ReferenceEquals(left,right))
            return ValidImmutableDictionary<TKey,TValue>(left,depth)?Comparison.KnownEqual:Comparison.Unknown;
        if(left.Count!=right.Count)
            return ValidImmutableDictionary<TKey,TValue>(left,depth)&&ValidImmutableDictionary<TKey,TValue>(right,depth)
                ?Comparison.KnownDifferent:Comparison.Unknown;
        Comparison result=Comparison.KnownEqual;
        foreach(var pair in left)
        {
            // Lookup can use a caller's case-insensitive comparer. Verify the
            // actual key too: JSON member names use ordinal equality.
            if(pair.Key is string text&&!WellFormedUtf16(text))return Comparison.Unknown;
            if(!right.TryGetKey(pair.Key,out var actualKey)||!EqualityComparer<TKey>.Default.Equals(pair.Key,actualKey))
            {
                return ValidImmutableDictionary<TKey,TValue>(left,depth)&&ValidImmutableDictionary<TKey,TValue>(right,depth)
                    ?Comparison.KnownDifferent:Comparison.Unknown;
            }
            Comparison current=CompareElement(pair.Value,right[actualKey],depth+1);
            if(current==Comparison.Unknown)return Comparison.Unknown;
            if(current==Comparison.KnownDifferent)result=current;
        }
        return result;
    }

    private static bool WellFormedUtf16(string value)
    {
        for(int i=0;i<value.Length;i++)
        {
            char current=value[i];
            if(!char.IsSurrogate(current))continue;
            if(!char.IsHighSurrogate(current)||++i>=value.Length||!char.IsLowSurrogate(value[i]))return false;
        }
        return true;
    }

    internal static bool Same(LocalGameplayProfile a,LocalGameplayProfile b,ArrayPool<byte> pool,int initialCapacity)
    {
        ArgumentNullException.ThrowIfNull(pool);
        if(initialCapacity<=0)throw new ArgumentOutOfRangeException(nameof(initialCapacity));
        if(ReferenceEquals(a,b))return true;
        // No object memo: even a record may contain a caller-owned array. Read
        // every current value, then avoid parsing equal canonical JSON twice.
        using var left=new JsonBuffer(pool,initialCapacity);
        using var right=new JsonBuffer(pool,initialCapacity);
        using(var writer=new Utf8JsonWriter(left)){JsonSerializer.Serialize(writer,a);writer.Flush();}
        using(var writer=new Utf8JsonWriter(right)){JsonSerializer.Serialize(writer,b);writer.Flush();}
        if(left.Written.Span.SequenceEqual(right.Written.Span))return true;
        // Object member order can differ. Preserve the complete JSON value
        // comparison, including arrays, numeric precision and future fields.
        // Documents borrow these buffers and must be disposed before the rents.
        using var leftDocument=JsonDocument.Parse(left.Written);
        using var rightDocument=JsonDocument.Parse(right.Written);
        return JsonElement.DeepEquals(leftDocument.RootElement,rightDocument.RootElement);
    }

    private sealed class JsonBuffer(ArrayPool<byte> pool,int initialCapacity) : IBufferWriter<byte>,IDisposable
    {
        private byte[]? _bytes=pool.Rent(initialCapacity);
        private int _written;
        internal ReadOnlyMemory<byte> Written=>new(_bytes??throw new ObjectDisposedException(nameof(JsonBuffer)),0,_written);
        public void Advance(int count)
        {
            var current=_bytes??throw new ObjectDisposedException(nameof(JsonBuffer));
            if(count<0||count>current.Length-_written)throw new ArgumentOutOfRangeException(nameof(count));
            _written+=count;
        }
        public Memory<byte> GetMemory(int sizeHint=0)=>Ensure(sizeHint).AsMemory(_written);
        public Span<byte> GetSpan(int sizeHint=0)=>Ensure(sizeHint).AsSpan(_written);
        private byte[] Ensure(int sizeHint)
        {
            var current=_bytes??throw new ObjectDisposedException(nameof(JsonBuffer));
            if(sizeHint<0)throw new ArgumentOutOfRangeException(nameof(sizeHint));
            sizeHint=Math.Max(1,sizeHint);
            if(sizeHint<=current.Length-_written)return current;
            int required=checked(_written+sizeHint);
            int capacity=(int)Math.Min(Array.MaxLength,Math.Max((long)required,(long)current.Length*2));
            if(capacity<required)throw new OutOfMemoryException();
            var next=pool.Rent(capacity);
            current.AsSpan(0,_written).CopyTo(next);
            _bytes=next;
            pool.Return(current,clearArray:true);
            return next;
        }
        public void Dispose()
        {
            var current=Interlocked.Exchange(ref _bytes,null);
            if(current is not null)pool.Return(current,clearArray:true);
        }
    }
}
